// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

public enum ActionStatus
{
    Applied,
    Queued,
    NothingToDo,
    TargetFolderMissing,
    ConfirmationRequired,

    /// <summary>The folder was never downloaded: what it holds must be read first (nothing was changed).</summary>
    FolderNotDownloaded,
}

/// <summary>What the server refused per account when a group of actions began (see <see cref="MessageActions.WatchServer"/>).</summary>
public sealed record ServerWatch(IReadOnlyDictionary<AccountId, long> Refused);

/// <summary>What became of changes on the server: it has them, they wait for it, or it refused some.</summary>
public enum ServerState
{
    Confirmed,
    Waiting,
    Refused,
}

/// <summary><paramref name="Refused"/>: changes the server refused, undone in the local cache.</summary>
public sealed record ServerOutcome(ServerState State, int Refused);

/// <summary>
/// Result of a message action. <see cref="ActionStatus.Applied"/>: in the local cache at once, sent to the server in
/// the background (<see cref="OperationProcessor.ServerReplied"/> says what the server made of it).
/// <see cref="ActionStatus.Queued"/> is kept for callers that wait for the server (a send that could not reach it).
/// </summary>
public sealed record ActionResult(ActionStatus Status, SyncReport? Server = null)
{
    public bool Succeeded => Status is ActionStatus.Applied or ActionStatus.Queued;

    /// <summary>The wanted state holds: applied, queued, or already so (nothing to do).</summary>
    public bool Reached => Succeeded || Status == ActionStatus.NothingToDo;
}

/// <summary>
/// Use cases changing messages: flags, move, archive, spam, delete. Every action is applied to the
/// local cache immediately, persisted in the operation queue, and returns: the server gets it in the
/// background, never waited for. When the server is unreachable the queue is replayed by the next
/// send or synchronization; a change the server refuses is undone from the server's state. Permanent
/// deletion always requires an explicit confirmation from the caller.
/// </summary>
public sealed class MessageActions
{
    private readonly IMailStore _store;
    private readonly IPendingOperationStore _queue;
    private readonly OperationProcessor _processor;

    public MessageActions(IMailStore store, IPendingOperationStore queue, OperationProcessor processor)
    {
        _store = store;
        _queue = queue;
        _processor = processor;
    }

    /// <summary>What the server made of the changes sent in the background (raised from a background thread).</summary>
    public event EventHandler<ServerReply>? ServerReplied
    {
        add => _processor.ServerReplied += value;
        remove => _processor.ServerReplied -= value;
    }

    /// <summary>Completes when the changes of an account were sent (or could not be): tests, closing.</summary>
    public Task WhenSentAsync(AccountId accountId) => _processor.WhenIdleAsync(accountId);

    /// <summary>Taken before a group of actions on these accounts, to tell afterwards what the server made of them.</summary>
    public ServerWatch WatchServer(IReadOnlyCollection<AccountId> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        return new ServerWatch(accounts.Distinct().ToDictionary(a => a, _processor.RefusedTotal));
    }

    /// <summary>
    /// Waits for the background sends of the accounts watched, then says what the server made of the changes made
    /// since <paramref name="watch"/>: it has them all, some wait for it (out of reach), or it refused some, which
    /// were undone here. A change refused once is sent a second time before the answer is given.
    /// </summary>
    public async Task<ServerOutcome> WhenServerRepliedAsync(ServerWatch watch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(watch);
        var waiting = 0;
        var refused = 0L;
        foreach (var (account, before) in watch.Refused)
        {
            var pending = 0;
            for (var pass = 0; pass < 2; pass++)
            {
                await _processor.WhenIdleAsync(account).WaitAsync(cancellationToken).ConfigureAwait(false);
                pending = await _queue.CountPendingAsync(account, cancellationToken).ConfigureAwait(false);
                if (pending == 0)
                {
                    break;
                }

                if (pass == 0)
                {
                    _processor.RequestFlush(account);
                }
            }

            waiting += pending;
            refused += _processor.RefusedTotal(account) - before;
        }

        return refused > 0 ? new ServerOutcome(ServerState.Refused, (int)refused)
            : waiting > 0 ? new ServerOutcome(ServerState.Waiting, 0)
            : new ServerOutcome(ServerState.Confirmed, 0);
    }

    public Task<ActionResult> MarkReadAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, bool read, CancellationToken cancellationToken) =>
        SetFlagsAsync(accountId, keys, read ? MessageMarks.Seen : MessageMarks.None, read ? MessageMarks.None : MessageMarks.Seen, cancellationToken);

    public Task<ActionResult> SetFlaggedAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, bool flagged, CancellationToken cancellationToken) =>
        SetFlagsAsync(accountId, keys, flagged ? MessageMarks.Flagged : MessageMarks.None, flagged ? MessageMarks.None : MessageMarks.Flagged, cancellationToken);

    public async Task<ActionResult> MoveAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, FolderId targetFolderId, CancellationToken cancellationToken)
    {
        var target = await _store.GetFolderAsync(targetFolderId, cancellationToken).ConfigureAwait(false);
        return target is null || !target.IsSelectable || target.AccountId != accountId
            ? new ActionResult(ActionStatus.TargetFolderMissing)
            : await MoveToAsync(accountId, keys, target, cancellationToken).ConfigureAwait(false);
    }

    public Task<ActionResult> ArchiveAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken) =>
        MoveToRoleAsync(accountId, keys, SpecialFolder.Archive, cancellationToken);

    public Task<ActionResult> MarkSpamAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken) =>
        MoveToRoleAsync(accountId, keys, SpecialFolder.Junk, cancellationToken);

    /// <summary>"Not spam": the messages go back to the inbox.</summary>
    public Task<ActionResult> MarkNotSpamAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken) =>
        MoveToRoleAsync(accountId, keys, SpecialFolder.Inbox, cancellationToken);

    /// <summary>
    /// Deletes messages. Those outside the Trash are moved to it; only those already in the Trash
    /// (all of them when the account has no Trash) are deleted permanently. When the selection holds
    /// at least one message that would be deleted permanently, nothing is done until the caller
    /// passes <paramref name="permanentConfirmed"/> (see <see cref="IsPermanentDeleteAsync"/>): the
    /// confirmation covers those messages only, the others still go to the Trash.
    /// </summary>
    public async Task<ActionResult> DeleteAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, bool permanentConfirmed, CancellationToken cancellationToken)
    {
        var messages = await _store.GetMessagesAsync(keys, cancellationToken).ConfigureAwait(false);
        if (messages.Count == 0)
        {
            return new ActionResult(ActionStatus.NothingToDo);
        }

        var trash = await _store.GetFolderByRoleAsync(accountId, SpecialFolder.Trash, cancellationToken).ConfigureAwait(false);
        var permanent = messages.Where(m => trash is null || m.FolderId == trash.Id).ToList();
        if (permanent.Count > 0 && !permanentConfirmed)
        {
            return new ActionResult(ActionStatus.ConfirmationRequired);
        }

        var result = new ActionResult(ActionStatus.NothingToDo);
        var toTrash = trash is null ? [] : messages.Where(m => m.FolderId != trash.Id).Select(m => m.Key).ToList();
        if (toTrash.Count > 0)
        {
            result = await MoveToAsync(accountId, toTrash, trash!, cancellationToken).ConfigureAwait(false);
        }

        if (permanent.Count == 0)
        {
            return result;
        }

        var removed = new List<MessageKey>();
        foreach (var group in permanent.GroupBy(m => (m.FolderId, m.UidValidity)))
        {
            var folder = await _store.GetFolderAsync(group.Key.FolderId, cancellationToken).ConfigureAwait(false);
            if (folder is null || folder.AccountId != accountId)
            {
                continue;
            }

            await _queue.EnqueueAsync(Operation(accountId, OperationKind.DeletePermanently, folder.Path, group.Key.UidValidity, group), cancellationToken).ConfigureAwait(false);
            removed.AddRange(group.Select(m => m.Key));
        }

        if (removed.Count == 0)
        {
            return result;
        }

        await _store.RemoveLocallyAsync(removed, cancellationToken).ConfigureAwait(false);
        return SendInBackground(accountId);
    }

    /// <summary>
    /// Marks the whole folder read, on the server too (messages not downloaded included), up to the newest
    /// message known now: mail arriving afterwards stays unread.
    /// </summary>
    public async Task<ActionResult> MarkFolderReadAsync(AccountId accountId, FolderId folderId, CancellationToken cancellationToken)
    {
        var folder = await _store.GetFolderAsync(folderId, cancellationToken).ConfigureAwait(false);
        if (folder is null || !folder.IsSelectable || folder.AccountId != accountId)
        {
            return new ActionResult(ActionStatus.TargetFolderMissing);
        }

        var state = await _store.GetSyncStateAsync(folderId, cancellationToken).ConfigureAwait(false);
        if (state.MaxUid == 0 && folder.UnreadCount > 0)
        {
            return new ActionResult(ActionStatus.FolderNotDownloaded);
        }

        if (state.MaxUid == 0
            || (folder.UnreadCount == 0 && (await _store.GetMessagesAsync(folderId, 0, 1, unreadOnly: true, cancellationToken).ConfigureAwait(false)).Count == 0))
        {
            return new ActionResult(ActionStatus.NothingToDo);
        }

        // Queued first, like every change (see SetFlagsAsync).
        await _queue.EnqueueAsync(
            new PendingOperation(0, accountId, OperationKind.MarkFolderRead, folder.Path, state.UidValidity, [state.MaxUid], MessageMarks.Seen, MessageMarks.None, null, null, 0),
            cancellationToken).ConfigureAwait(false);
        await _store.MarkFolderReadLocallyAsync(folderId, CancellationToken.None).ConfigureAwait(false);
        return SendInBackground(accountId);
    }

    /// <summary>Whether deleting these messages would be permanent (so the UI can ask first).</summary>
    public async Task<bool> IsPermanentDeleteAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken)
    {
        var trash = await _store.GetFolderByRoleAsync(accountId, SpecialFolder.Trash, cancellationToken).ConfigureAwait(false);
        if (trash is null)
        {
            return true;
        }

        var messages = await _store.GetMessagesAsync(keys, cancellationToken).ConfigureAwait(false);
        return messages.Any(m => m.FolderId == trash.Id);
    }

    /// <summary>
    /// Queues the change first, then shows it in the cache: a synchronization reading the queue in between sees the
    /// change pending and leaves these messages alone, instead of putting the server's old flags back.
    /// </summary>
    private async Task<ActionResult> SetFlagsAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, MessageMarks add, MessageMarks remove, CancellationToken cancellationToken)
    {
        var changing = (await _store.GetMessagesAsync(keys, cancellationToken).ConfigureAwait(false))
            .Where(m => ((m.Flags | add) & ~remove) != m.Flags)
            .ToList();
        var queued = new List<MessageKey>();
        foreach (var group in changing.GroupBy(m => (m.FolderId, m.UidValidity)))
        {
            var folder = await _store.GetFolderAsync(group.Key.FolderId, cancellationToken).ConfigureAwait(false);
            if (folder is not null && folder.AccountId == accountId)
            {
                await _queue.EnqueueAsync(Operation(accountId, OperationKind.SetFlags, folder.Path, group.Key.UidValidity, group) with { AddFlags = add, RemoveFlags = remove }, cancellationToken).ConfigureAwait(false);
                queued.AddRange(group.Select(m => m.Key));
            }
        }

        if (queued.Count == 0)
        {
            return new ActionResult(ActionStatus.NothingToDo);
        }

        await _store.SetFlagsLocallyAsync(queued, add, remove, CancellationToken.None).ConfigureAwait(false);
        return SendInBackground(accountId);
    }

    private async Task<ActionResult> MoveToRoleAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, SpecialFolder role, CancellationToken cancellationToken)
    {
        var target = await _store.GetFolderByRoleAsync(accountId, role, cancellationToken).ConfigureAwait(false);
        return target is null ? new ActionResult(ActionStatus.TargetFolderMissing) : await MoveToAsync(accountId, keys, target, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ActionResult> MoveToAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, MailFolder target, CancellationToken cancellationToken)
    {
        var messages = (await _store.GetMessagesAsync(keys, cancellationToken).ConfigureAwait(false)).Where(m => m.FolderId != target.Id).ToList();
        var moved = new List<MessageKey>();
        foreach (var group in messages.GroupBy(m => (m.FolderId, m.UidValidity)))
        {
            // A message of another account is never moved with this account's folders.
            var folder = await _store.GetFolderAsync(group.Key.FolderId, cancellationToken).ConfigureAwait(false);
            if (folder is not null && folder.AccountId == accountId)
            {
                await _queue.EnqueueAsync(Operation(accountId, OperationKind.Move, folder.Path, group.Key.UidValidity, group) with { TargetPath = target.Path }, cancellationToken).ConfigureAwait(false);
                moved.AddRange(group.Select(m => m.Key));
            }
        }

        if (moved.Count == 0)
        {
            return new ActionResult(ActionStatus.NothingToDo);
        }

        await _store.RemoveLocallyAsync(moved, cancellationToken).ConfigureAwait(false);
        return SendInBackground(accountId);
    }

    /// <summary>The change is in the cache and the queue: the server gets it in the background.</summary>
    private ActionResult SendInBackground(AccountId accountId)
    {
        _processor.RequestFlush(accountId);
        return new ActionResult(ActionStatus.Applied);
    }

    private static PendingOperation Operation(AccountId accountId, OperationKind kind, string path, uint uidValidity, IEnumerable<MessageSummary> messages) =>
        new(0, accountId, kind, path, uidValidity, [.. messages.Select(m => m.Uid).Order()], MessageMarks.None, MessageMarks.None, null, null, 0);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>What the server made of the changes sent in the background (<see cref="OperationProcessor.ServerReplied"/>).</summary>
/// <param name="Report">Outcome of the connection: not succeeded means the changes wait in the queue (offline, error).</param>
/// <param name="Rejected">Changes the server refused twice: they were undone in the local cache, from the server's state.</param>
public sealed record ServerReply(AccountId AccountId, SyncReport Report, int Rejected);

/// <summary>
/// Replays the pending operations of an account against the server, in order. Actions only queue their
/// operations and ask for a background send (<see cref="RequestFlush"/>): the interface never waits for the
/// server. Network failures stop the replay and keep the queue; operations whose mailbox was rebuilt
/// (UIDVALIDITY change) are dropped; an operation the server refuses is tried once more, then given up
/// and undone locally: the messages it touched are read again from the server, which is the reference.
/// Replaying an operation twice is harmless: flags and moves are idempotent by UID, and a copy to a folder
/// (Append) is skipped when the folder already holds a message with the same Message-ID.
/// </summary>
public sealed partial class OperationProcessor
{
    /// <summary>Tries of a message change the server refuses before it is given up and undone (one retry).</summary>
    public const int MaxAttempts = 2;

    /// <summary>Tries of a copy to a folder (Sent copy of a mail sent) refused by the server, one per send.</summary>
    public const int MaxAppendAttempts = 5;

    private readonly MailAccess _access;
    private readonly IPendingOperationStore _queue;
    private readonly IMailStore _store;
    private readonly ILogger<OperationProcessor> _logger;
    private readonly AccountLocks _locks;

    // Background sends: one running per account; a request during a send runs another pass after it.
    private readonly Lock _lock = new();
    private readonly Dictionary<AccountId, Task> _running = [];
    private readonly HashSet<AccountId> _again = [];

    // Changes the server refused for good, per account, since the application started.
    private readonly Dictionary<AccountId, long> _refused = [];

    /// <summary>How many changes of an account the server refused (and were undone) since the start: compared before and after an action.</summary>
    public long RefusedTotal(AccountId accountId)
    {
        lock (_lock)
        {
            return _refused.GetValueOrDefault(accountId);
        }
    }

    public OperationProcessor(MailAccess access, IPendingOperationStore queue, IMailStore store, ILogger<OperationProcessor> logger, AccountLocks? locks = null)
    {
        _access = access;
        _queue = queue;
        _store = store;
        _logger = logger;
        _locks = locks ?? AccountLocks.Shared;
    }

    /// <summary>
    /// Raised (from a background thread) when a background send could not reach the server, when it
    /// reached it again, and whenever refused changes were undone.
    /// </summary>
    public event EventHandler<ServerReply>? ServerReplied;

    /// <summary>
    /// Sends the queue of an account to the server in the background and returns at once. Requests made
    /// while a send runs are grouped into one more pass.
    /// </summary>
    public void RequestFlush(AccountId accountId)
    {
        lock (_lock)
        {
            if (_running.ContainsKey(accountId))
            {
                _again.Add(accountId);
                return;
            }

            _running[accountId] = Task.Run(() => RunInBackgroundAsync(accountId));
        }
    }

    /// <summary>Completes when no background send runs for the account (tests, closing).</summary>
    public async Task WhenIdleAsync(AccountId accountId)
    {
        while (true)
        {
            Task? running;
            lock (_lock)
            {
                running = _running.GetValueOrDefault(accountId);
            }

            if (running is null)
            {
                return;
            }

            await running.ConfigureAwait(false);
        }
    }

    private async Task RunInBackgroundAsync(AccountId accountId)
    {
        while (true)
        {
            try
            {
                var report = await FlushAsync(accountId, CancellationToken.None).ConfigureAwait(false);
                ServerReplied?.Invoke(this, new ServerReply(accountId, report, 0));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The queue is intact: the next action or synchronization sends it again.
                LogBackgroundFailed(ex.GetType().Name);
            }

            lock (_lock)
            {
                if (!_again.Remove(accountId))
                {
                    _running.Remove(accountId);
                    return;
                }
            }
        }
    }

    /// <summary>The queue of an account, read by a synchronization before it reads the server (see <see cref="LocallyChangedUids"/>).</summary>
    internal Task<IReadOnlyList<PendingOperation>> PendingAsync(AccountId accountId, CancellationToken cancellationToken) =>
        _queue.GetPendingAsync(accountId, cancellationToken);

    /// <summary>
    /// UIDs of a folder changed locally whose change is still in <paramref name="pending"/> (flags, move, deletion,
    /// folder marked read): a synchronization must neither bring them back nor reset their flags meanwhile.
    /// <paramref name="pending"/> is read before the server's state: a change completed in between is then
    /// only skipped once, while cache and server already agree.
    /// </summary>
    internal static IReadOnlySet<uint> LocallyChangedUids(IReadOnlyList<PendingOperation> pending, MailFolder folder, uint uidValidity, IEnumerable<uint> serverUids)
    {
        var changed = new HashSet<uint>();
        foreach (var operation in pending)
        {
            if (operation.FolderPath != folder.Path || operation.UidValidity != uidValidity)
            {
                continue;
            }

            if (operation.Kind == OperationKind.MarkFolderRead && operation.Uids.Count > 0)
            {
                changed.UnionWith(serverUids.Where(uid => uid <= operation.Uids[0]));
            }
            else if (operation.Kind is OperationKind.SetFlags or OperationKind.Move or OperationKind.DeletePermanently)
            {
                changed.UnionWith(operation.Uids);
            }
        }

        return changed;
    }

    public async Task<SyncReport> FlushAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        if (await _queue.CountPendingAsync(accountId, cancellationToken).ConfigureAwait(false) == 0)
        {
            return new SyncReport(SyncStatus.Success);
        }

        return await _access.RunAsync(accountId, (_, session, ct) => ApplyPendingAsync(accountId, session, ct), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Applies the queue with an already open session (also used at the start of a sync pass).</summary>
    public async Task<SyncReport> ApplyPendingAsync(AccountId accountId, IImapSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var gate = _locks.For(accountId, AccountWork.Operations);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        int rejected;
        try
        {
            rejected = await ApplyAsync(session, await _queue.GetPendingAsync(accountId, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }

        if (rejected > 0)
        {
            lock (_lock)
            {
                _refused[accountId] = _refused.GetValueOrDefault(accountId) + rejected;
            }

            ServerReplied?.Invoke(this, new ServerReply(accountId, new SyncReport(SyncStatus.Success), rejected));
        }

        return new SyncReport(SyncStatus.Success);
    }

    /// <summary>Applies the operations in order; returns how many the server refused (and were undone).</summary>
    private async Task<int> ApplyAsync(IImapSession session, IReadOnlyList<PendingOperation> pending, CancellationToken cancellationToken)
    {
        var rejected = 0;
        foreach (var operation in pending)
        {
            for (var attempt = operation.Attempts + 1; ; attempt++)
            {
                try
                {
                    await ApplyOneAsync(session, operation, cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (MailServerException ex) when (ex.Outcome is ProbeOutcome.Unreachable or ProbeOutcome.Timeout or ProbeOutcome.AuthenticationFailed or ProbeOutcome.CertificateRejected or ProbeOutcome.TlsUnavailable)
                {
                    // Connection-level problem: keep the queue intact and report it.
                    throw;
                }
                catch (MailServerException ex) when (operation.Kind == OperationKind.Append)
                {
                    // A copy (Sent) has nothing to undo locally: tried again at each send, parked after a few.
                    var giveUp = operation.Attempts + 1 >= MaxAppendAttempts;
                    LogFailed(operation.Id, operation.Kind, ex.Outcome, giveUp);
                    await _queue.RecordFailureAsync(operation.Id, ex.Outcome.ToString(), giveUp, cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (MailServerException ex)
                {
                    var giveUp = attempt >= MaxAttempts;
                    LogFailed(operation.Id, operation.Kind, ex.Outcome, giveUp);
                    if (!giveUp)
                    {
                        continue;
                    }

                    // Refused twice: the local cache goes back to what the server holds, then the operation is parked.
                    await RollBackAsync(session, operation, cancellationToken).ConfigureAwait(false);
                    await _queue.RecordFailureAsync(operation.Id, ex.Outcome.ToString(), giveUp: true, cancellationToken).ConfigureAwait(false);
                    rejected++;
                    break;
                }
            }
        }

        return rejected;
    }

    private async Task ApplyOneAsync(IImapSession session, PendingOperation operation, CancellationToken cancellationToken)
    {
        var status = await session.OpenFolderForWriteAsync(operation.FolderPath, cancellationToken).ConfigureAwait(false);
        if (status.UidValidity != operation.UidValidity && operation.Kind != OperationKind.Append)
        {
            LogDropped(operation.Id, operation.Kind);
            await _queue.CompleteAsync(operation.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        switch (operation.Kind)
        {
            case OperationKind.SetFlags:
                await session.StoreFlagsAsync(operation.Uids, operation.AddFlags, operation.RemoveFlags, cancellationToken).ConfigureAwait(false);
                break;
            case OperationKind.Move:
                await session.MoveAsync(operation.Uids, operation.TargetPath!, cancellationToken).ConfigureAwait(false);
                break;
            case OperationKind.DeletePermanently:
                await session.DeletePermanentlyAsync(operation.Uids, cancellationToken).ConfigureAwait(false);
                break;
            case OperationKind.Append:
                // A copy whose first try reached the server before the connection broke is not made twice.
                if (await IsAlreadyInFolderAsync(session, operation.Payload, cancellationToken).ConfigureAwait(false))
                {
                    LogAlreadyAppended(operation.Id);
                }
                else
                {
                    await session.AppendAsync(operation.FolderPath, operation.Payload ?? [], operation.AddFlags, cancellationToken).ConfigureAwait(false);
                }

                break;
            case OperationKind.MarkFolderRead when operation.Uids.Count > 0:
                var uids = await session.SearchUidsAsync(1, operation.Uids[0], cancellationToken).ConfigureAwait(false);
                if (uids.Count > 0)
                {
                    await session.StoreFlagsAsync(uids, MessageMarks.Seen, MessageMarks.None, cancellationToken).ConfigureAwait(false);
                }

                break;
        }

        await _queue.CompleteAsync(operation.Id, cancellationToken).ConfigureAwait(false);

        // Traceability of what was changed on the server (kinds and counts; folder names are personal data).
        LogApplied(operation.Id, operation.Kind, operation.Uids.Count);
    }

    /// <summary>
    /// Whether the open folder already holds the message of <paramref name="mime"/>: the server finds the
    /// candidates by text, then their Message-ID must be exactly the one of the message.
    /// </summary>
    private static async Task<bool> IsAlreadyInFolderAsync(IImapSession session, byte[]? mime, CancellationToken cancellationToken)
    {
        if (ConversationRules.NormalizeMessageId(MessageIdOf(mime)) is not { } id)
        {
            return false;
        }

        var candidates = await session.SearchTextAsync([new SearchTerm(SearchField.Any, id, Exact: true)], unreadOnly: false, flaggedOnly: false, cancellationToken).ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return false;
        }

        // The newest ones: a copy just made has the highest UIDs.
        var messages = await session.FetchMessagesAsync([.. candidates.Order().TakeLast(20)], cancellationToken).ConfigureAwait(false);
        return messages.Any(m => string.Equals(ConversationRules.NormalizeMessageId(m.MessageIdHeader), id, StringComparison.Ordinal));
    }

    /// <summary>The Message-ID header of a MIME message (its header section only is read), or null.</summary>
    internal static string? MessageIdOf(byte[]? mime)
    {
        if (mime is null || mime.Length == 0)
        {
            return null;
        }

        var text = Encoding.Latin1.GetString(mime, 0, Math.Min(mime.Length, 64 * 1024)).Replace("\r\n", "\n", StringComparison.Ordinal);
        var end = text.IndexOf("\n\n", StringComparison.Ordinal);
        var lines = (end < 0 ? text : text[..end]).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("Message-ID:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = new StringBuilder(lines[i]["Message-ID:".Length..]);
            while (i + 1 < lines.Length && lines[i + 1].Length > 0 && char.IsWhiteSpace(lines[i + 1][0]))
            {
                value.Append(lines[++i]);
            }

            return value.ToString().Trim();
        }

        return null;
    }

    /// <summary>
    /// Undoes a refused operation in the local cache from the server's state: the messages it touched are
    /// read again (a message taken off the list comes back, its flags are the server's). An incremental
    /// synchronization would not do it, as it only fetches messages newer than the cache.
    /// </summary>
    private async Task RollBackAsync(IImapSession session, PendingOperation operation, CancellationToken cancellationToken)
    {
        var folder = (await _store.GetFoldersAsync(operation.AccountId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(f => f.Path == operation.FolderPath);
        if (folder is null)
        {
            return;
        }

        var status = await session.OpenFolderAsync(operation.FolderPath, cancellationToken).ConfigureAwait(false);
        if (status.UidValidity != operation.UidValidity)
        {
            return;
        }

        if (operation.Kind == OperationKind.MarkFolderRead)
        {
            // Every cached message gets its flags from the server again.
            var state = await _store.GetSyncStateAsync(folder.Id, cancellationToken).ConfigureAwait(false);
            if (state.CachedCount > 0)
            {
                var flags = await session.FetchFlagsAsync(state.MinUid, cancellationToken).ConfigureAwait(false);
                await _store.ApplySyncAsync(new FolderSyncBatch(folder.Id, status, [], new KnownWindow(state.MinUid, flags)), cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            var messages = await SynchronizeAccount.FetchInPagesAsync(session, operation.Uids, cancellationToken).ConfigureAwait(false);
            await _store.ApplySyncAsync(new FolderSyncBatch(folder.Id, status, messages, null), cancellationToken).ConfigureAwait(false);
        }

        LogRolledBack(operation.Id, operation.Kind, operation.Uids.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Pending operation {OperationId} ({Kind}) applied to {Count} message(s)")]
    private partial void LogApplied(long operationId, OperationKind kind, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Pending operation {OperationId} (Append) skipped: the folder already holds the message")]
    private partial void LogAlreadyAppended(long operationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Pending operation {OperationId} ({Kind}) dropped: the mailbox was rebuilt on the server")]
    private partial void LogDropped(long operationId, OperationKind kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pending operation {OperationId} ({Kind}) refused by the server: {Outcome} (given up: {GiveUp})")]
    private partial void LogFailed(long operationId, OperationKind kind, ProbeOutcome outcome, bool giveUp);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pending operation {OperationId} ({Kind}) undone locally: {Count} message(s) read again from the server")]
    private partial void LogRolledBack(long operationId, OperationKind kind, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Background send of pending operations failed ({ExceptionType}); the queue is kept")]
    private partial void LogBackgroundFailed(string exceptionType);
}

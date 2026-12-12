// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>
/// Criteria of a search on the server, all required. Flagged (starred) messages are left out by default:
/// a clean-up never touches them unless asked.
/// </summary>
public sealed record MailSearch
{
    /// <summary>Terms typed in the search box (fields, exclusions; wildcards become the fragments between them).</summary>
    public IReadOnlyList<SearchTerm> Terms { get; init; } = [];

    /// <summary>Sender address or part of it (IMAP FROM).</summary>
    public string? From { get; init; }

    /// <summary>
    /// <see cref="From"/> is a whole address: the messages the server finds (IMAP FROM matches any
    /// part of the header) are kept only when their sender is exactly that address, ignoring case.
    /// </summary>
    public bool FromExact { get; init; }

    /// <summary>Subject containing this text (IMAP SUBJECT).</summary>
    public string? Subject { get; init; }

    /// <summary>A recipient containing this text (IMAP TO).</summary>
    public string? To { get; init; }

    /// <summary>Received before this day (IMAP BEFORE).</summary>
    public DateTimeOffset? Before { get; init; }

    /// <summary>Larger than this many bytes (IMAP LARGER).</summary>
    public long? LargerThan { get; init; }

    public bool UnreadOnly { get; init; }

    public bool ReadOnly { get; init; }

    public bool ExcludeFlagged { get; init; } = true;

    public bool FlaggedOnly { get; init; }
}

/// <summary>A light summary of a message on the server, enough to sort senders, sizes and dates.</summary>
public sealed record MessageDigest(uint Uid, MailboxAddress? From, DateTimeOffset Date, long Size, MessageMarks Flags, string Subject)
{
    /// <summary>The List-Unsubscribe header (links in angle brackets), when the message comes from a mailing list.</summary>
    public string? ListUnsubscribe { get; init; }

    /// <summary>The list accepts the one-click unsubscribe of RFC 8058 (List-Unsubscribe-Post).</summary>
    public bool OneClickUnsubscribe { get; init; }
}

public sealed record MailQuota(long UsedBytes, long LimitBytes)
{
    public double Ratio => LimitBytes <= 0 ? 0 : Math.Clamp((double)UsedBytes / LimitBytes, 0, 1);
}

public enum CleanupAction
{
    Archive,
    Trash,
    Spam,
    MarkRead,

    /// <summary>To the folder given by <see cref="CleanupTarget.Destination"/>.</summary>
    Move,

    /// <summary>Starred (flagged).</summary>
    Flag,
}

/// <summary>Where and what to clean: folders of an account and the criteria of the messages.</summary>
public sealed record CleanupTarget(AccountId AccountId, IReadOnlyList<FolderId> Folders, MailSearch Criteria)
{
    /// <summary>The folder of <see cref="CleanupAction.Move"/>.</summary>
    public FolderId? Destination { get; init; }
}

public sealed record CleanupResult(SyncStatus Status, int Done, int Total)
{
    /// <summary>The account has no folder to move to (no Archive, Trash or Spam folder): nothing was done.</summary>
    public bool MissingFolder { get; init; }

    /// <summary>
    /// The folder was rebuilt on the server since the messages were read (other UIDVALIDITY): their
    /// UIDs may now mean other messages, so nothing was done.
    /// </summary>
    public bool Stale { get; init; }

    public bool Succeeded => Status == SyncStatus.Success && !Stale;
}

/// <summary>One sender in the mailbox analysis: how much room and attention it takes.</summary>
public sealed record SenderStats(string Address, string? Name, int Count, long Size, int Unread, DateTimeOffset Last)
{
    public string? ListUnsubscribe { get; init; }

    public bool OneClickUnsubscribe { get; init; }
}

/// <summary>A message of the analysis, with its folder (to act on it alone).</summary>
public sealed record FolderDigest(FolderId FolderId, MessageDigest Digest)
{
    /// <summary>UIDVALIDITY of the folder when the message was read (0: unknown); its UID means nothing under another one.</summary>
    public uint UidValidity { get; init; }
}

/// <summary>What a mailbox is made of: senders, sizes, ages. Read from the server, never downloaded.</summary>
public sealed record MailboxAnalysis(
    int Total,
    long Size,
    int Unread,
    IReadOnlyList<SenderStats> Senders,
    IReadOnlyList<FolderDigest> Largest,
    IReadOnlyDictionary<DateOnly, int> PerMonth,
    IReadOnlyDictionary<int, int> UnreadByAgeYears);

public sealed record AnalysisProgress(int Read, int Total);

/// <summary>A mailing list of the mailbox: its sender, its messages (newest first) and the ways to leave it.</summary>
public sealed record Subscription(SenderStats Sender, IReadOnlyList<FolderDigest> Messages)
{
    public UnsubscribeOptions Options { get; } = UnsubscribeOptions.Parse(Sender.ListUnsubscribe, Sender.OneClickUnsubscribe);
}

/// <summary>
/// The big clean-up, on the server: counts and applies an action to every message matching criteria (not only
/// the downloaded ones), by batches, flagged messages spared by default; analyses a mailbox (senders, sizes,
/// ages) from light summaries; reads the quota. Deleting always means moving to the Trash.
/// </summary>
public sealed partial class MailboxCleanup
{
    /// <summary>Messages moved or marked per server command.</summary>
    public const int BatchSize = 250;

    /// <summary>Summaries read per server request during an analysis.</summary>
    public const int DigestBatch = 500;

    /// <summary>How many of the largest messages the analysis keeps.</summary>
    public const int LargestKept = 100;

    private static readonly SpecialFolder[] NotAnalysed = [SpecialFolder.Sent, SpecialFolder.Drafts, SpecialFolder.Trash, SpecialFolder.Junk];

    private readonly MailAccess _access;
    private readonly IMailStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger<MailboxCleanup> _logger;
    private readonly AccountLocks _locks;

    public MailboxCleanup(MailAccess access, IMailStore store, TimeProvider time, ILogger<MailboxCleanup> logger, AccountLocks? locks = null)
    {
        _access = access;
        _store = store;
        _time = time;
        _logger = logger;
        _locks = locks ?? AccountLocks.Shared;
    }

    /// <summary>The folders a clean-up or an analysis looks at by default: received mail (not Sent, Drafts, Trash or Spam).</summary>
    public async Task<IReadOnlyList<MailFolder>> DefaultFoldersAsync(AccountId accountId, CancellationToken cancellationToken) =>
        [.. (await _store.GetFoldersAsync(accountId, cancellationToken).ConfigureAwait(false)).Where(f => f.IsSelectable && !NotAnalysed.Contains(f.Role))];

    /// <summary>How many messages match, folder by folder, on the server.</summary>
    public async Task<(SyncStatus Status, int Total)> CountAsync(CleanupTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        var total = 0;
        var report = await WithAccountAsync(target.AccountId, async (session, ct) =>
        {
            foreach (var folder in await FoldersAsync(target.Folders, ct).ConfigureAwait(false))
            {
                await session.OpenFolderAsync(folder.Path, ct).ConfigureAwait(false);
                total += (await MatchingAsync(session, target.Criteria, ct).ConfigureAwait(false)).Count;
            }
        }, cancellationToken).ConfigureAwait(false);
        return (report.Status, total);
    }

    /// <summary>
    /// Applies <paramref name="action"/> to every message matching, by batches (progress: messages done). A message
    /// already in the destination stays there. The local cache forgets the moved messages at once.
    /// </summary>
    public async Task<CleanupResult> ApplyAsync(CleanupTarget target, CleanupAction action, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (await DestinationAsync(target.AccountId, action, target.Destination, cancellationToken).ConfigureAwait(false) is null && NeedsFolder(action))
        {
            return new CleanupResult(SyncStatus.Success, 0, 0) { MissingFolder = true };
        }

        var (done, total) = (0, 0);
        var report = await WithAccountAsync(target.AccountId, async (session, ct) =>
        {
            var destination = await DestinationAsync(target.AccountId, action, target.Destination, ct).ConfigureAwait(false);
            foreach (var folder in await FoldersAsync(target.Folders, ct).ConfigureAwait(false))
            {
                if (destination is not null && destination.Id == folder.Id)
                {
                    continue;
                }

                var status = await session.OpenFolderForWriteAsync(folder.Path, ct).ConfigureAwait(false);
                var uids = await MatchingAsync(session, target.Criteria, ct).ConfigureAwait(false);
                total += uids.Count;
                foreach (var batch in uids.OrderDescending().Chunk(BatchSize))
                {
                    await ApplyBatchAsync(session, folder, status.UidValidity, batch, action, destination, ct).ConfigureAwait(false);
                    done += batch.Length;
                    progress?.Report(done);
                }
            }
        }, cancellationToken).ConfigureAwait(false);
        LogApplied(target.AccountId, action, done);
        return new CleanupResult(report.Status, done, total);
    }

    /// <summary>
    /// The UIDs of the open folder matching <paramref name="criteria"/>. With <see cref="MailSearch.FromExact"/>,
    /// the server's answer is checked on the summaries: only the exact sender is kept, and flagged
    /// messages stay out unless asked for.
    /// </summary>
    private static async Task<IReadOnlyList<uint>> MatchingAsync(IImapSession session, MailSearch criteria, CancellationToken cancellationToken)
    {
        var uids = await session.SearchAsync(criteria, cancellationToken).ConfigureAwait(false);
        if (!criteria.FromExact || string.IsNullOrWhiteSpace(criteria.From) || uids.Count == 0)
        {
            return uids;
        }

        var wanted = criteria.From.Trim();
        var kept = new List<uint>();
        foreach (var batch in uids.Chunk(DigestBatch))
        {
            var digests = await session.FetchDigestsAsync(batch, cancellationToken).ConfigureAwait(false);
            kept.AddRange(digests
                .Where(d => string.Equals(d.From?.Address?.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                .Where(d => !criteria.ExcludeFlagged || !d.Flags.HasFlag(MessageMarks.Flagged))
                .Select(d => d.Uid));
        }

        return kept;
    }

    /// <summary>
    /// Applies <paramref name="action"/> to chosen messages of one folder (the largest ones, for instance).
    /// The UIDs are taken as they are: prefer the overload that checks the UIDVALIDITY they were read under.
    /// </summary>
    /// <summary>Only the Trash and the Spam folder can be emptied: nowhere else is mail deleted for good in one go.</summary>
    public static bool CanEmpty(SpecialFolder role) => role is SpecialFolder.Trash or SpecialFolder.Junk;

    /// <summary>
    /// Deletes for good every message of the Trash or of the Spam folder, on the server, by batches (progress:
    /// messages done). Any other folder is refused: nothing is done. The caller has asked the user first.
    /// </summary>
    public async Task<CleanupResult> EmptyAsync(AccountId accountId, FolderId folderId, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        if (await _store.GetFolderAsync(folderId, cancellationToken).ConfigureAwait(false) is not { } folder || folder.AccountId != accountId || !CanEmpty(folder.Role))
        {
            return new CleanupResult(SyncStatus.Success, 0, 0) { MissingFolder = true };
        }

        var (done, total) = (0, 0);
        var report = await WithAccountAsync(accountId, async (session, ct) =>
        {
            var status = await session.OpenFolderForWriteAsync(folder.Path, ct).ConfigureAwait(false);
            var uids = await session.SearchAsync(new MailSearch { ExcludeFlagged = false }, ct).ConfigureAwait(false);
            total = uids.Count;
            foreach (var batch in uids.Chunk(BatchSize))
            {
                await session.DeletePermanentlyAsync(batch, ct).ConfigureAwait(false);
                await _store.RemoveByUidsAsync(folder.Id, status.UidValidity, batch, ct).ConfigureAwait(false);
                done += batch.Length;
                progress?.Report(done);
            }
        }, cancellationToken).ConfigureAwait(false);
        LogEmptied(accountId, folder.Role, done);
        return new CleanupResult(report.Status, done, total);
    }

    public Task<CleanupResult> ApplyToAsync(AccountId accountId, FolderId folderId, IReadOnlyList<uint> uids, CleanupAction action, CancellationToken cancellationToken) =>
        ApplyToAsync(accountId, folderId, 0, uids, action, cancellationToken);

    /// <summary>
    /// Applies <paramref name="action"/> to chosen messages of one folder, read earlier under
    /// <paramref name="uidValidity"/> (0: not checked). When the folder has another UIDVALIDITY on the
    /// server now, nothing is done and the result is <see cref="CleanupResult.Stale"/>.
    /// </summary>
    public async Task<CleanupResult> ApplyToAsync(AccountId accountId, FolderId folderId, uint uidValidity, IReadOnlyList<uint> uids, CleanupAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uids);
        if (await IsMissingFolderAsync(accountId, action, cancellationToken).ConfigureAwait(false))
        {
            return new CleanupResult(SyncStatus.Success, 0, 0) { MissingFolder = true };
        }

        var done = 0;
        var stale = false;
        var report = await WithAccountAsync(accountId, async (session, ct) =>
        {
            var destination = await DestinationAsync(accountId, action, null, ct).ConfigureAwait(false);
            if (await _store.GetFolderAsync(folderId, ct).ConfigureAwait(false) is not { } folder || folder.AccountId != accountId || destination?.Id == folder.Id)
            {
                return;
            }

            var status = await session.OpenFolderForWriteAsync(folder.Path, ct).ConfigureAwait(false);
            if (uidValidity != 0 && status.UidValidity != uidValidity)
            {
                stale = true;
                return;
            }

            foreach (var batch in uids.Chunk(BatchSize))
            {
                await ApplyBatchAsync(session, folder, status.UidValidity, batch, action, destination, ct).ConfigureAwait(false);
                done += batch.Length;
            }
        }, cancellationToken).ConfigureAwait(false);
        if (stale)
        {
            LogStale(accountId);
        }

        return new CleanupResult(report.Status, done, uids.Count) { Stale = stale };
    }

    private async Task ApplyBatchAsync(IImapSession session, MailFolder folder, uint uidValidity, uint[] batch, CleanupAction action, MailFolder? destination, CancellationToken cancellationToken)
    {
        if (action == CleanupAction.MarkRead)
        {
            await session.StoreFlagsAsync(batch, MessageMarks.Seen, MessageMarks.None, cancellationToken).ConfigureAwait(false);
            await _store.SetSeenByUidsAsync(folder.Id, uidValidity, batch, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (action == CleanupAction.Flag)
        {
            // The cache takes the star at the next synchronization of the folder.
            await session.StoreFlagsAsync(batch, MessageMarks.Flagged, MessageMarks.None, cancellationToken).ConfigureAwait(false);
            return;
        }

        await session.MoveAsync(batch, destination!.Path, cancellationToken).ConfigureAwait(false);
        await _store.RemoveByUidsAsync(folder.Id, uidValidity, batch, cancellationToken).ConfigureAwait(false);
    }

    private static bool NeedsFolder(CleanupAction action) => action is not (CleanupAction.MarkRead or CleanupAction.Flag);

    private async Task<bool> IsMissingFolderAsync(AccountId accountId, CleanupAction action, CancellationToken cancellationToken) =>
        NeedsFolder(action) && await DestinationAsync(accountId, action, null, cancellationToken).ConfigureAwait(false) is null;

    private async Task<MailFolder?> DestinationAsync(AccountId accountId, CleanupAction action, FolderId? chosen, CancellationToken cancellationToken)
    {
        if (action == CleanupAction.Move)
        {
            return chosen is { } id ? await _store.GetFolderAsync(id, cancellationToken).ConfigureAwait(false) : null;
        }

        var role = action switch
        {
            CleanupAction.Archive => SpecialFolder.Archive,
            CleanupAction.Trash => SpecialFolder.Trash,
            CleanupAction.Spam => SpecialFolder.Junk,
            _ => SpecialFolder.None,
        };
        if (role == SpecialFolder.None)
        {
            return null;
        }

        return await _store.GetFolderByRoleAsync(accountId, role, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the light summary of every message of the folders and adds it up (progress: messages read).</summary>
    public async Task<(SyncStatus Status, MailboxAnalysis? Analysis)> AnalyzeAsync(AccountId accountId, IReadOnlyList<FolderId> folderIds, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        var (status, all) = await ReadDigestsAsync(accountId, folderIds, progress, cancellationToken).ConfigureAwait(false);
        return status == SyncStatus.Success ? (status, Summarize(all, _time.GetUtcNow())) : (status, null);
    }

    /// <summary>
    /// The mailing lists of an account: every sender of the received mail (not Sent, Drafts, Trash or Spam) whose
    /// messages carry a List-Unsubscribe header, with all its messages, newest first (progress: messages read).
    /// </summary>
    public async Task<(SyncStatus Status, IReadOnlyList<Subscription>? Subscriptions)> FindSubscriptionsAsync(AccountId accountId, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        var folders = await DefaultFoldersAsync(accountId, cancellationToken).ConfigureAwait(false);
        var (status, all) = await ReadDigestsAsync(accountId, [.. folders.Select(f => f.Id)], progress, cancellationToken).ConfigureAwait(false);
        return status == SyncStatus.Success ? (status, GroupSubscriptions(all)) : (status, null);
    }

    /// <summary>Groups summaries by sender, keeping the senders that are mailing lists (most messages first).</summary>
    public static IReadOnlyList<Subscription> GroupSubscriptions(IReadOnlyList<FolderDigest> digests)
    {
        ArgumentNullException.ThrowIfNull(digests);
        return [.. digests
            .Where(d => !string.IsNullOrWhiteSpace(d.Digest.From?.Address))
            .GroupBy(d => d.Digest.From!.Address.Trim().ToLowerInvariant())
            .Where(g => g.Any(d => !string.IsNullOrWhiteSpace(d.Digest.ListUnsubscribe)))
            .Select(g =>
            {
                var messages = g.OrderByDescending(d => d.Digest.Date).ToList();
                // The newest link: lists change their unsubscribe address, the old ones may be dead.
                var list = messages.Select(d => d.Digest).First(d => !string.IsNullOrWhiteSpace(d.ListUnsubscribe));
                var sender = new SenderStats(g.Key, messages.Select(d => d.Digest.From!.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)), messages.Count, messages.Sum(d => d.Digest.Size), messages.Count(d => !d.Digest.Flags.HasFlag(MessageMarks.Seen)), messages[0].Digest.Date)
                {
                    ListUnsubscribe = list.ListUnsubscribe,
                    OneClickUnsubscribe = list.OneClickUnsubscribe,
                };
                return new Subscription(sender, messages);
            })
            .OrderByDescending(s => s.Sender.Count).ThenByDescending(s => s.Sender.Last)];
    }

    /// <summary>Reads one message from the server to look at it, without keeping it (null: it is gone).</summary>
    public async Task<(SyncStatus Status, RemoteContent? Content)> ReadAsync(AccountId accountId, FolderDigest message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        RemoteContent? content = null;
        var report = await _access.RunAsync(accountId, async (_, session, ct) =>
        {
            if (await _store.GetFolderAsync(message.FolderId, ct).ConfigureAwait(false) is { } folder)
            {
                var validity = await session.SelectForReadingAsync(folder.Path, ct).ConfigureAwait(false);
                if (message.UidValidity != 0 && validity != message.UidValidity)
                {
                    // The folder was rebuilt: this UID may be another message now.
                    return new SyncReport(SyncStatus.Success);
                }

                content = await session.FetchContentAsync(message.Digest.Uid, message.Digest.Size, ct).ConfigureAwait(false);
            }

            return new SyncReport(SyncStatus.Success);
        }, cancellationToken).ConfigureAwait(false);
        return (report.Status, content);
    }

    /// <summary>Moves chosen messages, of any folders of the account, to the Trash (progress: messages done).</summary>
    public async Task<CleanupResult> TrashAsync(AccountId accountId, IReadOnlyList<FolderDigest> messages, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var (done, status) = (0, SyncStatus.Success);
        foreach (var folder in messages.GroupBy(m => (m.FolderId, m.UidValidity)))
        {
            var result = await ApplyToAsync(accountId, folder.Key.FolderId, folder.Key.UidValidity, [.. folder.Select(m => m.Digest.Uid)], CleanupAction.Trash, cancellationToken).ConfigureAwait(false);
            if (result.MissingFolder || result.Stale)
            {
                return result with { Done = done, Total = messages.Count };
            }

            done += result.Done;
            progress?.Report(done);
            if (!result.Succeeded)
            {
                status = result.Status;
                break;
            }
        }

        return new CleanupResult(status, done, messages.Count);
    }

    private async Task<(SyncStatus Status, List<FolderDigest> Digests)> ReadDigestsAsync(AccountId accountId, IReadOnlyList<FolderId> folderIds, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        var all = new List<FolderDigest>();
        var report = await WithAccountAsync(accountId, async (session, ct) =>
        {
            var folders = await FoldersAsync(folderIds, ct).ConfigureAwait(false);
            var plan = new List<(MailFolder Folder, IReadOnlyList<uint> Uids)>();
            foreach (var folder in folders)
            {
                var status = await session.OpenFolderAsync(folder.Path, ct).ConfigureAwait(false);
                plan.Add((folder, status.Count == 0 ? [] : await session.SearchUidsAsync(1, uint.MaxValue, ct).ConfigureAwait(false)));
            }

            var total = plan.Sum(p => p.Uids.Count);
            progress?.Report(new AnalysisProgress(0, total));
            foreach (var (folder, uids) in plan.Where(p => p.Uids.Count > 0))
            {
                var validity = (await session.OpenFolderAsync(folder.Path, ct).ConfigureAwait(false)).UidValidity;
                foreach (var batch in uids.OrderDescending().Chunk(DigestBatch))
                {
                    all.AddRange((await session.FetchDigestsAsync(batch, ct).ConfigureAwait(false)).Select(d => new FolderDigest(folder.Id, d) { UidValidity = validity }));
                    progress?.Report(new AnalysisProgress(all.Count, total));
                }
            }
        }, cancellationToken).ConfigureAwait(false);
        return (report.Status, all);
    }

    /// <summary>Adds the summaries up: senders by count, the largest messages, messages per month, unread per age (years).</summary>
    public static MailboxAnalysis Summarize(IReadOnlyList<FolderDigest> digests, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(digests);
        var senders = digests
            .Where(d => !string.IsNullOrWhiteSpace(d.Digest.From?.Address))
            .GroupBy(d => d.Digest.From!.Address.Trim().ToLowerInvariant())
            .Select(g =>
            {
                var latest = g.OrderByDescending(d => d.Digest.Date).First().Digest;
                var list = g.Select(d => d.Digest).FirstOrDefault(d => d.ListUnsubscribe is not null);
                return new SenderStats(g.Key, g.Select(d => d.Digest.From!.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)), g.Count(), g.Sum(d => d.Digest.Size), g.Count(d => !d.Digest.Flags.HasFlag(MessageMarks.Seen)), latest.Date)
                {
                    ListUnsubscribe = list?.ListUnsubscribe,
                    OneClickUnsubscribe = list?.OneClickUnsubscribe ?? false,
                };
            })
            .OrderByDescending(s => s.Count).ThenByDescending(s => s.Size)
            .ToList();
        var perMonth = digests
            .GroupBy(d => new DateOnly(d.Digest.Date.UtcDateTime.Year, d.Digest.Date.UtcDateTime.Month, 1))
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => g.Count());
        var unreadByAge = digests
            .Where(d => !d.Digest.Flags.HasFlag(MessageMarks.Seen))
            .GroupBy(d => Math.Clamp((int)((now - d.Digest.Date).TotalDays / 365.25), 0, 5))
            .ToDictionary(g => g.Key, g => g.Count());
        return new MailboxAnalysis(
            digests.Count,
            digests.Sum(d => d.Digest.Size),
            digests.Count(d => !d.Digest.Flags.HasFlag(MessageMarks.Seen)),
            senders,
            [.. digests.OrderByDescending(d => d.Digest.Size).Take(LargestKept)],
            perMonth,
            unreadByAge);
    }

    /// <summary>The storage used on the server, when it says (null otherwise).</summary>
    public async Task<MailQuota?> GetQuotaAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        MailQuota? quota = null;
        await _access.RunAsync(accountId, async (_, session, ct) =>
        {
            quota = await session.GetQuotaAsync(ct).ConfigureAwait(false);
            return new SyncReport(SyncStatus.Success);
        }, cancellationToken).ConfigureAwait(false);
        return quota;
    }

    private async Task<IReadOnlyList<MailFolder>> FoldersAsync(IReadOnlyList<FolderId> ids, CancellationToken cancellationToken)
    {
        var folders = new List<MailFolder>();
        foreach (var id in ids)
        {
            if (await _store.GetFolderAsync(id, cancellationToken).ConfigureAwait(false) is { IsSelectable: true } folder)
            {
                folders.Add(folder);
            }
        }

        return folders;
    }

    private async Task<SyncReport> WithAccountAsync(AccountId accountId, Func<IImapSession, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        var gate = _locks.For(accountId, AccountWork.Mailbox);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _access.RunAsync(accountId, async (_, session, ct) =>
            {
                await work(session, ct).ConfigureAwait(false);
                return new SyncReport(SyncStatus.Success);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: {Role} emptied, {Count} messages deleted for good")]
    private partial void LogEmptied(AccountId accountId, SpecialFolder role, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Clean-up of account {AccountId}: the folder was rebuilt on the server since it was read, nothing done")]
    private partial void LogStale(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Clean-up of account {AccountId}: {Action} applied to {Count} messages")]
    private partial void LogApplied(AccountId accountId, CleanupAction action, int count);
}

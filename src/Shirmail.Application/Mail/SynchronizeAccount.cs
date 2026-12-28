// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

public enum SyncStatus
{
    Success,
    AccountNotFound,
    MissingPassword,
    SecretVaultUnavailable,
    ServerError,

    /// <summary>The OAuth sign-in was revoked or expired: the user must sign in again.</summary>
    ReauthorizationRequired,
}

public sealed record SyncReport(SyncStatus Status, ProbeOutcome? ServerOutcome = null, int NewMessages = 0)
{
    public bool Succeeded => Status == SyncStatus.Success;
}

public enum SyncStep
{
    /// <summary>The folder list is saved in the cache.</summary>
    FoldersSaved,

    /// <summary>A page of a folder's first download is saved (<see cref="SyncProgress.Saved"/> of <see cref="SyncProgress.Total"/>).</summary>
    MessagesSaved,
}

/// <summary>Reported while a pass runs, so that what is already cached can be shown before the pass ends.</summary>
public sealed record SyncProgress(SyncStep Step, FolderId? FolderId = null, int Saved = 0, int Total = 0);

/// <summary>
/// Use case: refresh the folder list of an account and synchronize a folder (INBOX by default).
/// One pass at a time per account; passes are idempotent and safe to retry after any failure.
/// <para>
/// Out of sight (<see cref="MailPace.IsSparing"/>), a pass reads the new mail of INBOX only, and nothing more than its
/// state when nothing moved. The folder list, the counters and Sent wait for <see cref="FullPassEvery"/>, or for the
/// user to come back (<see cref="IsBehind"/>).
/// </para>
/// </summary>
public sealed partial class SynchronizeAccount
{
    /// <summary>Default of <see cref="InitialWindowSize"/>.</summary>
    public const int InitialWindow = 500;

    private int _initialWindowSize = InitialWindow;

    /// <summary>
    /// Messages listed on the first synchronization of a folder (newest first; user setting). Older ones
    /// are listed on demand (<see cref="LoadOlderAsync"/>), so a large mailbox is never listed whole.
    /// </summary>
    public int InitialWindowSize
    {
        get => Volatile.Read(ref _initialWindowSize);
        set => Volatile.Write(ref _initialWindowSize, Math.Clamp(value, Preferences.UserPreferences.MinSyncWindow, Preferences.UserPreferences.MaxSyncWindow));
    }

    /// <summary>Envelopes requested per IMAP FETCH.</summary>
    public const int FetchPageSize = 200;

    /// <summary>First page of a folder's first download: about one screen of the list.</summary>
    public const int FirstPageSize = 25;

    /// <summary>One pass at a time per folder of this cache (folder ids are local to one database).</summary>
    private readonly ConcurrentDictionary<FolderId, SemaphoreSlim> _folderGates = new();

    private readonly MailAccess _access;
    private readonly IMailStore _store;
    private readonly OperationProcessor _operations;
    private readonly ILogger<SynchronizeAccount> _logger;
    private readonly AccountLocks _locks;
    private readonly InboxMarks? _inboxes;
    private readonly MailPace _pace;
    private readonly TimeProvider _time;

    /// <summary>Out of sight, how long an account goes without a pass that reads everything.</summary>
    public static readonly TimeSpan FullPassEvery = TimeSpan.FromHours(1);

    /// <summary>When everything was last read, for the accounts read since this process started.</summary>
    private readonly ConcurrentDictionary<AccountId, DateTimeOffset> _fullPasses = new();

    /// <summary>The accounts whose new mail only was read since then.</summary>
    private readonly ConcurrentDictionary<AccountId, byte> _behind = new();

    /// <summary>Each folder as the server described it when it was last read: the same description means nothing moved.</summary>
    private readonly ConcurrentDictionary<FolderId, FolderStatus> _lastRead = new();

    /// <param name="locks">The account locks shared with the clean-up and the folder changes (<see cref="AccountLocks.Shared"/> by default).</param>
    /// <param name="inboxes">Told how far each inbox was read, for those who watch it.</param>
    /// <param name="pace">What the device allows (everything by default).</param>
    public SynchronizeAccount(MailAccess access, IMailStore store, OperationProcessor operations, ILogger<SynchronizeAccount> logger, AccountLocks? locks = null, InboxMarks? inboxes = null, MailPace? pace = null, TimeProvider? time = null)
    {
        _access = access;
        _store = store;
        _operations = operations;
        _logger = logger;
        _locks = locks ?? AccountLocks.Shared;
        _inboxes = inboxes;
        _pace = pace ?? new MailPace();
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Whether the last pass on this account read its new mail only.</summary>
    public bool IsBehind(AccountId accountId) => _behind.ContainsKey(accountId);

    /// <summary>The new messages of the inbox the user was not told about.</summary>
    internal async Task<IReadOnlyList<MessageKey>> GetArrivalsAsync(AccountId accountId, CancellationToken cancellationToken) =>
        (await _store.GetArrivalsAsync(accountId, 0, cancellationToken).ConfigureAwait(false)).Keys;

    public Task<SyncReport> ExecuteAsync(AccountId accountId, FolderId? folderId, CancellationToken cancellationToken) =>
        ExecuteAsync(accountId, folderId, null, cancellationToken);

    /// <summary>
    /// One pass: the folder list first, then, in parallel and each on its own connection, the folder
    /// shown (INBOX by default), the counters of the other folders and Sent. <paramref name="progress"/>
    /// hears of each step, so the folders and the first messages appear long before the pass ends.
    /// </summary>
    public async Task<SyncReport> ExecuteAsync(AccountId accountId, FolderId? folderId, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        var gate = _locks.For(accountId, AccountWork.Mailbox);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pace.IsSparing
                && _fullPasses.TryGetValue(accountId, out var last)
                && _time.GetUtcNow() - last < FullPassEvery
                && (await _store.GetFoldersAsync(accountId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(f => f.Role == SpecialFolder.Inbox && f.IsSelectable) is { } inbox)
            {
                return await ReadNewMailAsync(accountId, inbox, cancellationToken).ConfigureAwait(false);
            }

            IReadOnlyList<MailFolder> folders = [];
            var listed = await _access.RunAsync(accountId, async (account, session, ct) =>
            {
                // Local intentions first, so the server state we read back already includes them.
                // They are not cut short by a change of network: only the reading is.
                await _operations.ApplyPendingAsync(account.Id, session, cancellationToken).ConfigureAwait(false);
                folders = await _store.SaveFoldersAsync(account.Id, await session.ListFoldersAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                return new SyncReport(SyncStatus.Success);
            }, cancellationToken, endsWithNetwork: true).ConfigureAwait(false);
            if (!listed.Succeeded)
            {
                return listed;
            }

            progress?.Report(new SyncProgress(SyncStep.FoldersSaved));
            var target = folderId is { } id
                ? folders.FirstOrDefault(f => f.Id == id)
                : folders.FirstOrDefault(f => f.Role == SpecialFolder.Inbox);
            var others = folders.Where(f => f.IsSelectable && f.Id != target?.Id).ToList();

            var added = 0;
            var passes = new List<Func<Task<SyncReport>>>();
            if (target is { IsSelectable: true })
            {
                passes.Add(() => _access.RunAsync(accountId, async (_, session, ct) =>
                {
                    added = await SyncFolderAsync(session, target, progress, ct).ConfigureAwait(false);
                    await ThreadCachedMessagesAsync(session, target, ct).ConfigureAwait(false);
                    return new SyncReport(SyncStatus.Success);
                }, cancellationToken, endsWithNetwork: true));
            }

            if (others.Count > 0)
            {
                passes.Add(() => _access.RunAsync(accountId, async (_, session, ct) =>
                {
                    await UpdateCountsAsync(session, accountId, others, ct).ConfigureAwait(false);
                    return new SyncReport(SyncStatus.Success);
                }, cancellationToken, endsWithNetwork: true));
            }

            // Conversations include the user's replies: Sent follows INBOX.
            if (target?.Role == SpecialFolder.Inbox && folders.FirstOrDefault(f => f.Role == SpecialFolder.Sent && f.IsSelectable) is { } sent)
            {
                passes.Add(() => _access.RunAsync(accountId, async (_, session, ct) =>
                {
                    await SyncFolderAsync(session, sent, null, ct).ConfigureAwait(false);
                    await ThreadCachedMessagesAsync(session, sent, ct).ConfigureAwait(false);
                    return new SyncReport(SyncStatus.Success);
                }, cancellationToken, endsWithNetwork: true));
            }

            var reports = _pace.IsSparing
                ? await OneByOneAsync(passes).ConfigureAwait(false)
                : await Task.WhenAll(passes.Select(pass => pass())).ConfigureAwait(false);
            if (reports.FirstOrDefault(r => !r.Succeeded) is { } failed)
            {
                return failed;
            }

            _fullPasses[accountId] = _time.GetUtcNow();
            _behind.TryRemove(accountId, out _);
            LogSynced(accountId, folders.Count, added);
            return new SyncReport(SyncStatus.Success, NewMessages: added);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Nobody waits for the result: one connection does everything, up to the first failure.</summary>
    private static async Task<IReadOnlyList<SyncReport>> OneByOneAsync(List<Func<Task<SyncReport>>> passes)
    {
        var reports = new List<SyncReport>(passes.Count);
        foreach (var pass in passes)
        {
            reports.Add(await pass().ConfigureAwait(false));
            if (!reports[^1].Succeeded)
            {
                break;
            }
        }

        return reports;
    }

    /// <summary>The pass of an account nobody looks at: what was changed here is sent, then the new mail of INBOX is read.</summary>
    private async Task<SyncReport> ReadNewMailAsync(AccountId accountId, MailFolder inbox, CancellationToken cancellationToken)
    {
        var added = 0;
        var report = await _access.RunAsync(accountId, async (account, session, ct) =>
        {
            await _operations.ApplyPendingAsync(account.Id, session, cancellationToken).ConfigureAwait(false);
            added = await SyncFolderAsync(session, inbox, null, ct, onlyIfMoved: true).ConfigureAwait(false);
            if (added > 0)
            {
                await ThreadCachedMessagesAsync(session, inbox, ct).ConfigureAwait(false);
            }

            return new SyncReport(SyncStatus.Success);
        }, cancellationToken, endsWithNetwork: true).ConfigureAwait(false);
        if (!report.Succeeded)
        {
            return report;
        }

        _behind[accountId] = 0;
        LogNewMailRead(accountId, added);
        return report with { NewMessages = added };
    }

    /// <summary>
    /// Downloads up to <paramref name="count"/> messages older than the cached window of a folder.
    /// Returns how many were added and whether older messages remain on the server.
    /// </summary>
    public async Task<(SyncReport Report, int Added, bool HasMore)> LoadOlderAsync(AccountId accountId, FolderId folderId, int count, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var gate = _locks.For(accountId, AccountWork.Mailbox);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var added = 0;
        var hasMore = false;
        try
        {
            var report = await _access.RunAsync(accountId, async (_, session, ct) =>
            {
                var folder = await _store.GetFolderAsync(folderId, ct).ConfigureAwait(false);
                if (folder is null || !folder.IsSelectable)
                {
                    return new SyncReport(SyncStatus.Success);
                }

                var state = await _store.GetSyncStateAsync(folderId, ct).ConfigureAwait(false);
                if (state.CachedCount == 0 || state.MinUid <= 1)
                {
                    return new SyncReport(SyncStatus.Success);
                }

                var status = await session.OpenFolderAsync(folder.Path, ct).ConfigureAwait(false);
                if (status.UidValidity != state.UidValidity)
                {
                    // The mailbox was rebuilt on the server: a regular pass resets the cache.
                    added = await SyncFolderAsync(session, folder, null, ct).ConfigureAwait(false);
                    return new SyncReport(SyncStatus.Success);
                }

                var older = await session.SearchUidsAsync(1, state.MinUid - 1, ct).ConfigureAwait(false);
                var page = older.OrderDescending().Take(count).ToList();
                hasMore = older.Count > page.Count;
                var messages = await FetchInPagesAsync(session, page, ct).ConfigureAwait(false);
                await _store.ApplySyncAsync(new FolderSyncBatch(folderId, status, messages, null), ct).ConfigureAwait(false);
                added = messages.Count;
                return new SyncReport(SyncStatus.Success);
            }, cancellationToken).ConfigureAwait(false);
            return (report, added, hasMore);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Most messages a search on the server downloads at once (newest first).</summary>
    public const int MaxServerResults = 200;

    /// <summary>
    /// Searches the server for messages not downloaded yet: in <paramref name="folderId"/>, or in every folder of
    /// the account. The messages found are saved outside the folder's window (found by the local search, readable,
    /// kept offline), never filling the folder list with a gap. Returns how many were found on the server and how
    /// many of them were new here.
    /// </summary>
    public async Task<(SyncReport Report, int Found, int Added)> SearchServerAsync(AccountId accountId, SearchQuery query, FolderId? folderId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var terms = query.Terms;
        if (terms.Count == 0 && !query.UnreadOnly && !query.FlaggedOnly)
        {
            return (new SyncReport(SyncStatus.Success), 0, 0);
        }

        var folders = folderId is { } only
            ? [.. new[] { await _store.GetFolderAsync(only, cancellationToken).ConfigureAwait(false) }.OfType<MailFolder>()]
            : await _store.GetFoldersAsync(accountId, cancellationToken).ConfigureAwait(false);
        var gate = _locks.For(accountId, AccountWork.Mailbox);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var found = 0;
        var added = 0;
        try
        {
            var report = await _access.RunAsync(accountId, async (_, session, ct) =>
            {
                foreach (var folder in folders.Where(f => f.IsSelectable))
                {
                    if (added >= MaxServerResults)
                    {
                        break;
                    }

                    var status = await session.OpenFolderAsync(folder.Path, ct).ConfigureAwait(false);
                    var uids = await session.SearchTextAsync(terms, query.UnreadOnly, query.FlaggedOnly, ct).ConfigureAwait(false);
                    found += uids.Count;
                    var cached = await _store.GetCachedUidsAsync(folder.Id, status.UidValidity, ct).ConfigureAwait(false);
                    var missing = uids.Where(u => !cached.Contains(u)).OrderDescending().Take(MaxServerResults - added).ToList();
                    if (missing.Count == 0)
                    {
                        continue;
                    }

                    var messages = await FetchInPagesAsync(session, missing, ct).ConfigureAwait(false);
                    await _store.ApplySyncAsync(new FolderSyncBatch(folder.Id, status, messages, null) { OutsideWindow = true }, ct).ConfigureAwait(false);
                    added += messages.Count;
                }

                return new SyncReport(SyncStatus.Success);
            }, cancellationToken).ConfigureAwait(false);
            LogServerSearch(accountId, found, added);
            return (report, found, added);
        }
        finally
        {
            gate.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Server search for account {AccountId}: {Found} found, {Added} downloaded")]
    private partial void LogServerSearch(AccountId accountId, int found, int added);

    /// <summary>
    /// Downloads one folder now (a folder opened before it was ever downloaded), without waiting for
    /// the pass that may be running: its newest messages, page by page, reported through
    /// <paramref name="progress"/>. Only this folder is locked, never the account.
    /// </summary>
    public async Task<SyncReport> SyncFolderNowAsync(AccountId accountId, FolderId folderId, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        var folder = await _store.GetFolderAsync(folderId, cancellationToken).ConfigureAwait(false);
        if (folder is not { IsSelectable: true })
        {
            return new SyncReport(SyncStatus.Success);
        }

        return await _access.RunAsync(accountId, async (_, session, ct) =>
        {
            var added = await SyncFolderAsync(session, folder, progress, ct).ConfigureAwait(false);
            await ThreadCachedMessagesAsync(session, folder, ct).ConfigureAwait(false);
            return new SyncReport(SyncStatus.Success, NewMessages: added);
        }, cancellationToken, endsWithNetwork: true).ConfigureAwait(false);
    }

    /// <summary>
    /// The counters of the folders not shown, as the server has them. A folder changed on this device meanwhile, or with a
    /// change still to be sent, keeps its own: the server's would take the user back to before what they have just done.
    /// </summary>
    private async Task UpdateCountsAsync(IImapSession session, AccountId accountId, IReadOnlyList<MailFolder> folders, CancellationToken cancellationToken)
    {
        var before = folders.ToDictionary(f => f.Path, f => (f.Id, Changes: _store.LocalChangesOf(f.Id)));
        var waiting = (await _operations.PendingAsync(accountId, cancellationToken).ConfigureAwait(false)).Select(o => o.FolderPath).ToHashSet();
        var counts = await session.GetCountsAsync([.. before.Keys], cancellationToken).ConfigureAwait(false);
        await _store.UpdateCountsAsync(
            accountId,
            counts.Where(c => !waiting.Contains(c.Key) && before.TryGetValue(c.Key, out var known) && _store.LocalChangesOf(known.Id) == known.Changes)
                .ToDictionary(c => c.Key, c => c.Value),
            cancellationToken).ConfigureAwait(false);
    }

    /// <param name="onlyIfMoved">Nothing more is asked when the server describes the folder as it did when it was last read.</param>
    internal async Task<int> SyncFolderAsync(IImapSession session, MailFolder folder, IProgress<SyncProgress>? progress, CancellationToken cancellationToken, bool onlyIfMoved = false)
    {
        // A folder downloaded at once (opened) and by a pass at the same time: one after the other,
        // the second continues from what the first saved.
        var gate = _folderGates.GetOrAdd(folder.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await SyncFolderLockedAsync(session, folder, progress, onlyIfMoved, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<int> SyncFolderLockedAsync(IImapSession session, MailFolder folder, IProgress<SyncProgress>? progress, bool onlyIfMoved, CancellationToken cancellationToken)
    {
        // What this device changes from now on, then the queue, both before the server: a change made or sent while the
        // server answers is recognized, never reverted.
        var localChanges = _store.LocalChangesOf(folder.Id);
        var waiting = await _operations.PendingAsync(folder.AccountId, cancellationToken).ConfigureAwait(false);
        var state = await _store.GetSyncStateAsync(folder.Id, cancellationToken).ConfigureAwait(false);
        var status = await session.OpenFolderAsync(folder.Path, cancellationToken).ConfigureAwait(false);
        if (onlyIfMoved && waiting.Count == 0 && status.UidNext > 0 && _lastRead.TryGetValue(folder.Id, out var known) && known == status)
        {
            MarkRead(folder, status);
            return 0;
        }

        // Until it is read whole, it counts as not read.
        _lastRead.TryRemove(folder.Id, out _);
        var sameMailbox = state.UidValidity == status.UidValidity;
        var continuing = state.CachedCount > 0 && sameMailbox;

        // New mail starts after what was read, even when nothing is left of it (an inbox the user empties).
        uint? newFrom = continuing ? Math.Max(state.MaxUid + 1, state.ReadUpTo) : sameMailbox && state.ReadUpTo > 0 ? state.ReadUpTo : null;

        IReadOnlyList<uint> newUids;
        KnownWindow? window = null;
        ulong? flagsModSeq = null;
        var incremental = false;
        if (continuing)
        {
            incremental = ReadsChangesOnly(folder.Id, state, status);
            IReadOnlyDictionary<uint, MessageMarks> flags;
            IReadOnlySet<uint>? present = null;
            if (incremental)
            {
                // CONDSTORE: the UIDs tell expunged and new messages, the flags come for the changed messages only.
                present = new HashSet<uint>(await session.SearchUidsAsync(state.MinUid, uint.MaxValue, cancellationToken).ConfigureAwait(false));
                flags = status.HighestModSeq == state.FlagsModSeq
                    ? new Dictionary<uint, MessageMarks>()
                    : await session.FetchFlagsChangedSinceAsync(state.MinUid, state.FlagsModSeq, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                flags = await session.FetchFlagsAsync(state.MinUid, cancellationToken).ConfigureAwait(false);
            }

            IEnumerable<uint> serverUids = present ?? (IEnumerable<uint>)flags.Keys;
            var pending = OperationProcessor.LocallyChangedUids(waiting, folder, status.UidValidity, serverUids);
            window = new KnownWindow(state.MinUid, flags) { Pending = pending, Present = present };
            newUids = [.. serverUids.Where(uid => uid > state.MaxUid && !pending.Contains(uid)).OrderDescending()];

            // The flags read are those of the moment the folder was opened, or newer. A message left as changed locally
            // was not read: the saved sequence stays where it was, so that the next pass reads it again.
            if (status.HighestModSeq > 0 && pending.Count == 0)
            {
                flagsModSeq = status.HighestModSeq;
            }
        }
        else
        {
            // First pass or UIDVALIDITY changed: the cache is rebuilt from the newest messages.
            var all = status.Count == 0 ? [] : await session.SearchUidsAsync(1, uint.MaxValue, cancellationToken).ConfigureAwait(false);
            newUids = [.. all.OrderDescending().Take(InitialWindowSize)];

            // Read once the last page is saved: an interrupted first download never takes older mail for new mail.
            var readUpTo = ReadUpTo(status, newUids);

            // Saved page by page, newest first, a small page first so the list fills at once. The
            // cache stays the newest messages without a gap: an interrupted pass continues next time.
            var saved = 0;
            var pages = ProgressivePages(newUids).ToList();
            foreach (var page in pages.DefaultIfEmpty([]))
            {
                var fetched = page.Length == 0 ? [] : await session.FetchMessagesAsync(page, cancellationToken).ConfigureAwait(false);
                // Once the first page is on screen, its messages can be read or removed while the others arrive.
                var batch = new FolderSyncBatch(folder.Id, status, fetched, null)
                {
                    LocalChanges = saved == 0 ? null : localChanges,
                    ReadUpTo = saved + page.Length == newUids.Count ? readUpTo : null,
                    NewFrom = newFrom,
                };
                await _store.ApplySyncAsync(batch, cancellationToken).ConfigureAwait(false);
                saved += page.Length;
                progress?.Report(new SyncProgress(SyncStep.MessagesSaved, folder.Id, saved, newUids.Count));
            }

            _lastRead[folder.Id] = status;
            MarkRead(folder, status);
            return CountFrom(newUids, newFrom);
        }

        var messages = await FetchInPagesAsync(session, newUids, cancellationToken).ConfigureAwait(false);
        await _store.ApplySyncAsync(new FolderSyncBatch(folder.Id, status, messages, window) { FlagsModSeq = flagsModSeq, LocalChanges = localChanges, ReadUpTo = ReadUpTo(status, newUids), NewFrom = newFrom }, cancellationToken).ConfigureAwait(false);
        CountPass(folder.Id, incremental, flagsModSeq is not null);
        if (window is not { Pending.Count: > 0 })
        {
            // A message left as changed locally was not read: the next pass looks at it again.
            _lastRead[folder.Id] = status;
        }

        MarkRead(folder, status);
        return CountFrom([.. messages.Select(m => m.Uid)], newFrom);
    }

    /// <summary>The UID below which a pass has read everything: a message may have arrived after the folder was opened.</summary>
    private static uint ReadUpTo(FolderStatus status, IReadOnlyList<uint> read) => Math.Max(status.UidNext, read.Count > 0 ? read.Max() + 1 : 0);

    private static int CountFrom(IReadOnlyList<uint> uids, uint? from) => from is { } first ? uids.Count(uid => uid >= first) : 0;

    private void MarkRead(MailFolder folder, FolderStatus status)
    {
        if (folder.Role == SpecialFolder.Inbox && status.UidNext > 0)
        {
            _inboxes?.Set(folder.AccountId, new InboxMark(status.UidValidity, status.UidNext));
        }
    }

    /// <summary>Passes reading only the changed flags (CONDSTORE) between two passes reading the whole window.</summary>
    public const int IncrementalPassesBetweenFullReads = 20;

    /// <summary>
    /// Per folder, how many passes read only the changed flags since the last one that read the whole window and saved
    /// its modification sequence while this process runs. Absent: the whole window is read first, so a sequence
    /// saved by an earlier version or an interrupted pass is never trusted without being checked once.
    /// </summary>
    private readonly ConcurrentDictionary<FolderId, int> _changesOnlyPasses = new();

    /// <summary>
    /// Whether this pass may read the flags changed since the saved modification sequence only: the server keeps
    /// them, the sequence was saved in this process by a whole read, it did not go back, and a whole read is not due.
    /// </summary>
    private bool ReadsChangesOnly(FolderId folderId, FolderSyncState state, FolderStatus status) =>
        status.HighestModSeq > 0
        && state.FlagsModSeq > 0
        && state.FlagsModSeq <= status.HighestModSeq
        && _changesOnlyPasses.TryGetValue(folderId, out var passes)
        && passes < IncrementalPassesBetweenFullReads;

    private void CountPass(FolderId folderId, bool incremental, bool saved)
    {
        if (incremental)
        {
            _changesOnlyPasses.AddOrUpdate(folderId, 1, (_, passes) => passes + 1);
        }
        else if (saved)
        {
            _changesOnlyPasses[folderId] = 0;
        }
        else
        {
            _changesOnlyPasses.TryRemove(folderId, out _);
        }
    }

    /// <summary>
    /// Cached messages without threading headers (In-Reply-To, References) or without their kind of mail are
    /// read again, a bounded number per pass, from the open folder.
    /// </summary>
    private async Task ThreadCachedMessagesAsync(IImapSession session, MailFolder folder, CancellationToken cancellationToken)
    {
        var uids = await _store.GetUnthreadedUidsAsync(folder.Id, InitialWindow, cancellationToken).ConfigureAwait(false);
        if (uids.Count > 0)
        {
            await _store.ApplyThreadingAsync(folder.Id, await FetchInPagesAsync(session, uids, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }

        // The kind of mail (Stacks) of messages cached before it was kept: read again the same way.
        var unclassified = await _store.GetUnclassifiedUidsAsync(folder.Id, InitialWindow, cancellationToken).ConfigureAwait(false);
        if (unclassified.Count > 0)
        {
            await _store.ApplyClassificationAsync(folder.Id, await FetchInPagesAsync(session, unclassified, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Pages of 25, 50, 100, then <see cref="FetchPageSize"/>: the first screen comes back after one short request.</summary>
    internal static IEnumerable<uint[]> ProgressivePages(IReadOnlyList<uint> uids)
    {
        var size = FirstPageSize;
        for (var start = 0; start < uids.Count; start += size, size = Math.Min(size * 2, FetchPageSize))
        {
            yield return [.. uids.Skip(start).Take(size)];
        }
    }

    internal static async Task<IReadOnlyList<RemoteMessage>> FetchInPagesAsync(IImapSession session, IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        var result = new List<RemoteMessage>(uids.Count);
        foreach (var page in uids.Chunk(FetchPageSize))
        {
            result.AddRange(await session.FetchMessagesAsync(page, cancellationToken).ConfigureAwait(false));
        }

        return result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} synchronized: {FolderCount} folders, {NewMessages} new messages")]
    private partial void LogSynced(AccountId accountId, int folderCount, int newMessages);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: new mail read out of sight, {NewMessages} new messages")]
    private partial void LogNewMailRead(AccountId accountId, int newMessages);
}

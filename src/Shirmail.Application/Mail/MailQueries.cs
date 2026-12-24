// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Shirmail.Application.Mail;

public enum ContentStatus
{
    Loaded,
    NotFound,
    Unavailable,
}

public sealed record ContentResult(ContentStatus Status, MessageContent? Content, SyncReport? Failure = null);

/// <summary>Read-side use cases for the mailbox views (cache first, server when needed).</summary>
public sealed partial class MailQueries
{
    private readonly IMailStore _store;
    private readonly MailAccess _access;
    private readonly ILogger<MailQueries> _logger;

    private readonly Smime.ISmimeReader? _smime;

    public MailQueries(IMailStore store, MailAccess access, ILogger<MailQueries>? logger = null, Smime.ISmimeReader? smime = null)
    {
        _smime = smime;
        _store = store;
        _access = access;
        _logger = logger ?? NullLogger<MailQueries>.Instance;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A message could not be downloaded ahead ({ExceptionType}); the others continue")]
    private partial void LogPrefetchFailed(string exceptionType);

    public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(AccountId accountId, CancellationToken cancellationToken) =>
        _store.GetFoldersAsync(accountId, cancellationToken);

    /// <summary>The folders of every account at once (the counters of the navigation).</summary>
    public Task<IReadOnlyList<MailFolder>> GetAllFoldersAsync(CancellationToken cancellationToken) => _store.GetAllFoldersAsync(cancellationToken);

    /// <summary>The cached summary of one message (null: not in the cache).</summary>
    public Task<MessageSummary?> GetMessageAsync(MessageKey key, CancellationToken cancellationToken) => _store.GetMessageAsync(key, cancellationToken);

    /// <summary>The cached summary of the message of an account that carries this Message-ID header, wherever it is now (null: none).</summary>
    public Task<MessageSummary?> FindByMessageIdAsync(AccountId accountId, string messageId, CancellationToken cancellationToken) =>
        _store.FindByMessageIdAsync(accountId, messageId, cancellationToken);

    /// <summary>
    /// The new messages of the inbox the user was not told about (<paramref name="among"/> these, or all), at most
    /// <paramref name="limit"/> of them to name.
    /// </summary>
    public Task<Arrivals> GetArrivalsAsync(AccountId accountId, int limit, CancellationToken cancellationToken, IReadOnlyCollection<MessageKey>? among = null) =>
        _store.GetArrivalsAsync(accountId, limit, cancellationToken, among);

    /// <summary>The user was told about these messages, or has seen them arrive.</summary>
    public Task ForgetArrivalsAsync(IReadOnlyCollection<MessageKey> messages, CancellationToken cancellationToken) =>
        _store.ForgetArrivalsAsync(messages, cancellationToken);

    /// <summary>The cached summaries of several messages; unknown keys are left out.</summary>
    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken) => _store.GetMessagesAsync(keys, cancellationToken);

    /// <summary>Folders the navigation shows unfolded.</summary>
    /// <summary>The stacks of the Stacks page, named and in order, pinned ones first.</summary>
    public async Task<IReadOnlyList<MessageStack>> GetStacksAsync(StackQuery query, StackOrder order, IReadOnlySet<string> pinned, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var stacks = await _store.GetStacksAsync(query, cancellationToken).ConfigureAwait(false);
        return MessageStacks.Arrange(stacks, order, pinned, query.AccountAddresses);
    }

    /// <summary>What a stack's card lists: its newest messages and its senders.</summary>
    public Task<StackDetails> GetStackDetailsAsync(StackQuery query, string key, int messages, int senders, CancellationToken cancellationToken) =>
        _store.GetStackDetailsAsync(query, key, messages, senders, cancellationToken);

    /// <summary>Every message of a stack, for an action on all of them.</summary>
    public Task<IReadOnlyList<StackTarget>> GetStackTargetsAsync(StackQuery query, string key, CancellationToken cancellationToken) =>
        _store.GetStackTargetsAsync(query, key, cancellationToken);

    public Task<StackCoverage> GetStackCoverageAsync(IReadOnlyList<FolderId> folderIds, CancellationToken cancellationToken) =>
        _store.GetStackCoverageAsync(folderIds, cancellationToken);

    public Task<IReadOnlySet<FolderId>> GetExpandedFoldersAsync(CancellationToken cancellationToken) => _store.GetExpandedFoldersAsync(cancellationToken);

    public Task SetFolderExpandedAsync(FolderId folderId, bool expanded, CancellationToken cancellationToken) => _store.SetFolderExpandedAsync(folderId, expanded, cancellationToken);

    /// <summary>Largest page returned by one query; longer lists are read page by page.</summary>
    public const int MaxPage = 1000;

    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(FolderId folderId, int offset, int limit, CancellationToken cancellationToken) =>
        GetMessagesAsync(folderId, offset, limit, unreadOnly: false, cancellationToken);

    /// <summary>One page of a folder, newest first; <paramref name="unreadOnly"/> keeps unread messages only (the "Unread" filter).</summary>
    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(FolderId folderId, int offset, int limit, bool unreadOnly, CancellationToken cancellationToken, MessageOrder order = MessageOrder.Newest)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return _store.GetMessagesAsync(folderId, offset, Math.Min(limit, MaxPage), unreadOnly, cancellationToken, order);
    }

    /// <summary>One page of several folders merged by date (the INBOX of every account, for the unified inbox).</summary>
    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(IReadOnlyList<FolderId> folderIds, int offset, int limit, CancellationToken cancellationToken) =>
        GetMessagesAsync(folderIds, offset, limit, unreadOnly: false, cancellationToken);

    /// <summary>One page of several folders merged by date; <paramref name="unreadOnly"/> keeps unread messages only.</summary>
    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(IReadOnlyList<FolderId> folderIds, int offset, int limit, bool unreadOnly, CancellationToken cancellationToken, MessageOrder order = MessageOrder.Newest)
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return folderIds.Count == 0
            ? Task.FromResult<IReadOnlyList<MessageSummary>>([])
            : _store.GetMessagesAsync(folderIds, offset, Math.Min(limit, MaxPage), unreadOnly, cancellationToken, order);
    }

    /// <summary>The page of messages after <paramref name="after"/>, newest first (scrolling down a list in the default order).</summary>
    public Task<IReadOnlyList<MessageSummary>> GetMessagesAfterAsync(IReadOnlyList<FolderId> folderIds, ListCursor after, int limit, bool unreadOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return folderIds.Count == 0
            ? Task.FromResult<IReadOnlyList<MessageSummary>>([])
            : _store.GetMessagesAfterAsync(folderIds, after, Math.Min(limit, MaxPage), unreadOnly, cancellationToken);
    }

    /// <summary>The page of conversations after <paramref name="after"/>, newest first.</summary>
    public Task<IReadOnlyList<MessageSummary>> GetConversationsAfterAsync(IReadOnlyList<FolderId> folderIds, ListCursor after, int limit, bool unreadOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return folderIds.Count == 0
            ? Task.FromResult<IReadOnlyList<MessageSummary>>([])
            : _store.GetConversationsAfterAsync(folderIds, after, Math.Min(limit, MaxPage), unreadOnly, cancellationToken);
    }

    /// <summary>One page of conversations of these folders, newest first.</summary>
    public Task<IReadOnlyList<MessageSummary>> GetConversationsAsync(IReadOnlyList<FolderId> folderIds, int offset, int limit, CancellationToken cancellationToken) =>
        GetConversationsAsync(folderIds, offset, limit, unreadOnly: false, cancellationToken);

    /// <summary>One page of conversations, newest first; <paramref name="unreadOnly"/> keeps those with an unread message.</summary>
    public Task<IReadOnlyList<MessageSummary>> GetConversationsAsync(IReadOnlyList<FolderId> folderIds, int offset, int limit, bool unreadOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return folderIds.Count == 0
            ? Task.FromResult<IReadOnlyList<MessageSummary>>([])
            : _store.GetConversationsAsync(folderIds, offset, Math.Min(limit, MaxPage), unreadOnly, cancellationToken);
    }

    /// <summary>Every message of a conversation, oldest first (copies once, trash and spam left out).</summary>
    public Task<IReadOnlyList<MessageSummary>> GetConversationAsync(AccountId accountId, long threadId, CancellationToken cancellationToken) =>
        _store.GetConversationAsync(accountId, threadId, cancellationToken);

    /// <summary>Downloads ahead the newest INBOX messages not cached yet (see <see cref="PrefetchFolderAsync"/>).</summary>
    public async Task<int> PrefetchInboxAsync(AccountId accountId, PrefetchOptions options, CancellationToken cancellationToken)
    {
        var inbox = (await _store.GetFoldersAsync(accountId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(f => f.Role == SpecialFolder.Inbox);
        return inbox is null ? 0 : await PrefetchFolderAsync(accountId, inbox.Id, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads the content of the newest messages of a folder that are not cached yet, a few at a time
    /// (an opened message never waits behind a long batch): called after each synchronization for INBOX,
    /// and when the user opens a folder or loads more of it. Nothing is marked read; nothing but the
    /// account's own server is contacted. Returns how many were downloaded.
    /// </summary>
    public async Task<int> PrefetchFolderAsync(AccountId accountId, FolderId folderId, PrefetchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var keys = await _store.GetUncachedKeysAsync(folderId, options.Count, options.MaxSize, cancellationToken).ConfigureAwait(false);
        var downloaded = 0;

        // The server unreachable: stop the batch rather than trying every message.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            await Parallel.ForEachAsync(
                keys,
                new ParallelOptions { MaxDegreeOfParallelism = options.Parallelism, CancellationToken = stop.Token },
                async (key, ct) =>
                {
                    ContentResult result;
                    try
                    {
                        result = await GetContentAsync(accountId, key, ct).ConfigureAwait(false);
                    }
#pragma warning disable CA1031 // One message failing (database busy, unreadable content) must not stop the others.
                    catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                    {
                        LogPrefetchFailed(ex.GetType().Name);
                        return;
                    }

                    if (result.Status == ContentStatus.Unavailable)
                    {
                        await stop.CancelAsync().ConfigureAwait(false);
                    }
                    else if (result.Status == ContentStatus.Loaded)
                    {
                        Interlocked.Increment(ref downloaded);
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Stopped: the server could not be reached.
        }

        return downloaded;
    }

    /// <summary>Returns the safe text of a message, downloading it once when it is not cached yet.</summary>
    public async Task<ContentResult> GetContentAsync(AccountId accountId, MessageKey key, CancellationToken cancellationToken)
    {
        var cached = await _store.GetContentAsync(key, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            return new ContentResult(ContentStatus.Loaded, cached);
        }

        var summary = await _store.GetMessageAsync(key, cancellationToken).ConfigureAwait(false);
        var folder = summary is null ? null : await _store.GetFolderAsync(summary.FolderId, cancellationToken).ConfigureAwait(false);
        if (summary is null || folder is null)
        {
            return new ContentResult(ContentStatus.NotFound, null);
        }

        MessageContent? content = null;
        var report = await _access.RunAsync(accountId, async (_, session, ct) =>
        {
            if (await session.SelectForReadingAsync(folder.Path, ct).ConfigureAwait(false) != summary.UidValidity)
            {
                return new SyncReport(SyncStatus.Success);
            }

            var remote = await session.FetchContentAsync(summary.Uid, summary.Size, ct).ConfigureAwait(false);
            if (remote is not null)
            {
                remote = await ReadableAsync(accountId, summary.From?.Address, remote, ct).ConfigureAwait(false);
                content = new MessageContent(key, remote.PlainText, remote.HadHtml, remote.Cc, remote.Attachments, remote.Html, remote.BlockedRemoteImages)
                {
                    Calendar = remote.Calendar,
                    ListUnsubscribe = remote.ListUnsubscribe,
                    OneClickUnsubscribe = remote.OneClickUnsubscribe,
                    Protection = remote.Protection,
                    ProtectedMime = remote.ProtectedMime,
                };
                await _store.SaveContentAsync(content, ct).ConfigureAwait(false);
            }

            return new SyncReport(SyncStatus.Success);
        }, cancellationToken).ConfigureAwait(false);

        if (!report.Succeeded)
        {
            return new ContentResult(ContentStatus.Unavailable, null, report);
        }

        return content is null ? new ContentResult(ContentStatus.NotFound, null) : new ContentResult(ContentStatus.Loaded, content);
    }

    /// <summary>
    /// What is cached of a protected message: a signed one keeps its text (its signature is checked again each time it
    /// is shown); an encrypted one keeps only its original, still encrypted bytes, so no decrypted text ever reaches the
    /// cache, the search index, the previews or the notifications.
    /// </summary>
    private async Task<RemoteContent> ReadableAsync(Domain.Accounts.AccountId accountId, string? from, RemoteContent remote, CancellationToken cancellationToken)
    {
        if (remote.Protection != MessageProtection.SignedOnly || remote.ProtectedMime is null || _smime is null)
        {
            return remote;
        }

        var read = await _smime.ReadAsync(accountId, remote.ProtectedMime, from, cancellationToken).ConfigureAwait(false);
        return read.Content is { } inner
            ? inner with { Protection = remote.Protection, ProtectedMime = remote.ProtectedMime }
            : remote;
    }
}

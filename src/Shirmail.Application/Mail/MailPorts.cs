// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>The calendar part (untrusted iCalendar text) of a downloaded message, with its account and sender.</summary>
public sealed record ReceivedCalendarPart(MessageKey Key, AccountId AccountId, string? SenderAddress, string Calendar);

/// <summary>A folder as advertised by the server.</summary>
public sealed record RemoteFolder(string Path, string Name, char? Delimiter, SpecialFolder Role, bool IsSelectable);

/// <summary>State of a selected folder (RFC 3501 / 7162); <c>HighestModSeq</c> is 0 when the server keeps no modification sequences.</summary>
public sealed record FolderStatus(uint UidValidity, uint UidNext, int Count, int Unread, ulong HighestModSeq);

/// <summary>Envelope of a server message, before it gets a local key.</summary>
public sealed record RemoteMessage(
    uint Uid,
    string Subject,
    MailboxAddress? From,
    IReadOnlyList<MailboxAddress> To,
    DateTimeOffset Date,
    string Preview,
    MessageMarks Flags,
    bool HasAttachments,
    long Size,
    string? MessageIdHeader)
{
    /// <summary>Message-ID this message answers (In-Reply-To).</summary>
    public string? InReplyTo { get; init; }

    /// <summary>What kind of mail it is, read from its list and automatic-sending headers.</summary>
    public MailKind Kind { get; init; }

    /// <summary>The List-Id header, as received (null: not sent through a list).</summary>
    public string? ListId { get; init; }

    /// <summary>Message-IDs of the conversation before this message (References), oldest first.</summary>
    public IReadOnlyList<string> References { get; init; } = [];
}

/// <summary>Body of a message as fetched: plain text always, sanitized HTML when the message has an HTML part.</summary>
public sealed record RemoteContent(
    string PlainText,
    bool HadHtml,
    IReadOnlyList<MailboxAddress> Cc,
    IReadOnlyList<AttachmentInfo> Attachments,
    string? Html = null,
    int BlockedRemoteImages = 0)
{
    /// <summary>The calendar part of an invitation (untrusted iCalendar text), or null.</summary>
    public string? Calendar { get; init; }

    /// <summary>The List-Unsubscribe header of the message, as received (untrusted), or null.</summary>
    public string? ListUnsubscribe { get; init; }

    /// <summary>The list declares the one-click unsubscribe of RFC 8058.</summary>
    public bool OneClickUnsubscribe { get; init; }

    /// <summary>S/MIME protection found on the message (see <see cref="MessageContent.Protection"/>).</summary>
    public MessageProtection Protection { get; init; }

    /// <summary>The original bytes of a protected message, as received, or null.</summary>
    public byte[]? ProtectedMime { get; init; }
}

/// <summary>The message contents kept on this device for an account: how many, and their size.</summary>
public sealed record StoredContent(AccountId AccountId, int Messages, long Bytes);

/// <summary>A failure reported by a mail server or the network, as a translatable code.</summary>
public sealed class MailServerException : Exception
{
    public MailServerException()
        : this(ProbeOutcome.ProtocolError)
    {
    }

    public MailServerException(string message)
        : base(message)
    {
        Outcome = ProbeOutcome.ProtocolError;
    }

    public MailServerException(string message, Exception innerException)
        : base(message, innerException)
    {
        Outcome = ProbeOutcome.ProtocolError;
    }

    public MailServerException(ProbeOutcome outcome, Exception? innerException = null)
        : base($"Mail server operation failed: {outcome}", innerException)
    {
        Outcome = outcome;
    }

    public ProbeOutcome Outcome { get; }
}

/// <summary>
/// An authenticated IMAP session. One session serves one synchronization pass; it is not
/// thread-safe. Failures throw <see cref="MailServerException"/>; cancellation throws
/// <see cref="OperationCanceledException"/>.
/// </summary>
public interface IImapSession : IImapWriter, IAsyncDisposable
{
    Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Creates a folder named <paramref name="name"/> below <paramref name="parentPath"/> (null: at the top of the
    /// personal namespace) and subscribes to it; returns its path.
    /// </summary>
    Task<string> CreateFolderAsync(string? parentPath, string name, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This server connection cannot create folders.");

    /// <summary>Renames or moves a folder, its subfolders with it (IMAP RENAME); returns the new path.</summary>
    Task<string> RenameFolderAsync(string path, string? newParentPath, string newName, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This server connection cannot rename folders.");

    /// <summary>Deletes an (emptied) folder on the server (IMAP DELETE) and unsubscribes from it.</summary>
    Task DeleteFolderAsync(string path, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This server connection cannot delete folders.");

    /// <summary>Message and unread counts of folders (IMAP STATUS); folders that cannot be queried are omitted.</summary>
    Task<IReadOnlyDictionary<string, FolderCounts>> GetCountsAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken);

    /// <summary>Opens the folder read-only and returns its state.</summary>
    Task<FolderStatus> OpenFolderAsync(string path, CancellationToken cancellationToken);

    /// <summary>UIDs present in the opened folder between <paramref name="fromUid"/> and <paramref name="toUid"/> (inclusive).</summary>
    Task<IReadOnlyList<uint>> SearchUidsAsync(uint fromUid, uint toUid, CancellationToken cancellationToken);

    /// <summary>
    /// Searches the opened folder on the server (IMAP SEARCH TEXT: headers and text), every term required;
    /// unread or flagged only when asked. Servers without full-text search may only match the headers.
    /// </summary>
    Task<IReadOnlyList<uint>> SearchTextAsync(IReadOnlyList<SearchTerm> terms, bool unreadOnly, bool flaggedOnly, CancellationToken cancellationToken);

    /// <summary>Searches the opened folder on the server with several criteria at once (all required).</summary>
    Task<IReadOnlyList<uint>> SearchAsync(MailSearch criteria, CancellationToken cancellationToken);

    /// <summary>A light summary (sender, date, size, flags, unsubscribe link) of messages of the opened folder, for the clean-up.</summary>
    Task<IReadOnlyList<MessageDigest>> FetchDigestsAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken);

    /// <summary>Storage used and allowed on the server (IMAP QUOTA), or null when the server does not say.</summary>
    Task<MailQuota?> GetQuotaAsync(CancellationToken cancellationToken);

    /// <summary>Flags of every message whose UID is at least <paramref name="fromUid"/>; absent UIDs were expunged.</summary>
    Task<IReadOnlyDictionary<uint, MessageMarks>> FetchFlagsAsync(uint fromUid, CancellationToken cancellationToken);

    /// <summary>
    /// Flags of the messages whose UID is at least <paramref name="fromUid"/> and whose modification sequence is
    /// above <paramref name="modSeq"/> (CONDSTORE, <c>FETCH … (FLAGS) (CHANGEDSINCE n)</c>). Absent UIDs did not
    /// change, or were expunged: the caller lists the UIDs to tell. A server without modification sequences
    /// returns the flags of every message, as <see cref="FetchFlagsAsync"/>.
    /// </summary>
    Task<IReadOnlyDictionary<uint, MessageMarks>> FetchFlagsChangedSinceAsync(uint fromUid, ulong modSeq, CancellationToken cancellationToken) =>
        FetchFlagsAsync(fromUid, cancellationToken);

    /// <summary>Envelopes of the given UIDs in the opened folder.</summary>
    Task<IReadOnlyList<RemoteMessage>> FetchMessagesAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken);

    /// <summary>
    /// Downloads and converts one message to safe text, without marking it as read. <paramref name="knownSize"/>
    /// (from the cache; 0 when unknown) lets a small message come in a single request: its attachments
    /// then have no part specifier yet (see <see cref="FetchAttachmentsAsync"/>).
    /// </summary>
    Task<RemoteContent?> FetchContentAsync(uint uid, long knownSize, CancellationToken cancellationToken);

    /// <summary>
    /// The header section of a message of the opened folder as received (BODY.PEEK[HEADER]), in order, without
    /// marking it as read; null when the message is gone.
    /// </summary>
    Task<IReadOnlyList<HeaderField>?> FetchHeadersAsync(uint uid, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This server connection cannot read message headers.");

    /// <summary>The attachments of a message as the server numbers them (part specifiers), in message order.</summary>
    Task<IReadOnlyList<AttachmentInfo>> FetchAttachmentsAsync(uint uid, CancellationToken cancellationToken);

    /// <summary>
    /// Opens INBOX and waits (IMAP IDLE) until the server reports a new, removed or changed message, or until the wait
    /// is to be renewed: the connection has then just answered. Returns at once when the server has no IDLE, or when
    /// the inbox has already moved on from <see cref="InboxWatch.Known"/>.
    /// </summary>
    Task<InboxWait> WaitForInboxChangeAsync(InboxWatch watch, CancellationToken cancellationToken);

    /// <summary>
    /// Selects a folder to read messages from it (contents, attachments) and returns its UIDVALIDITY;
    /// nothing is sent when it is already selected. Synchronization uses <see cref="OpenFolderAsync"/>,
    /// whose counters are fresh.
    /// </summary>
    Task<uint> SelectForReadingAsync(string path, CancellationToken cancellationToken);

    /// <summary>True when the connection still answers (IMAP NOOP), so that it can be used again.</summary>
    Task<bool> IsAliveAsync(CancellationToken cancellationToken);
}

public enum InboxChange
{
    Changed,
    Unsupported,

    /// <summary>Nothing new, and the connection still answers: the wait begins again.</summary>
    None,
}

/// <summary>How far an inbox is: its UIDVALIDITY, and the UID its next message will have.</summary>
public sealed record InboxMark(uint UidValidity, uint UidNext);

/// <summary>A wait for the changes of INBOX: how long at most, and the inbox as already known (null: not known).</summary>
public sealed record InboxWatch(TimeSpan RenewEvery, InboxMark? Known = null)
{
    /// <summary>Ends the wait early, to renew it.</summary>
    public CancellationToken Renew { get; init; }

    /// <summary>Called just before the server is waited for.</summary>
    public Action? Waiting { get; init; }

    /// <summary>Called as soon as the wait ends, on any thread, before the server has confirmed it.</summary>
    public Action? Woken { get; init; }
}

/// <summary>How a wait ended; <see cref="Inbox"/> is the inbox as it was found when the wait began.</summary>
public readonly record struct InboxWait(InboxChange Change, InboxMark? Inbox = null);

public interface IImapSessionFactory
{
    Task<IImapSession> OpenAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken);
}

/// <summary>Local cache of folders and messages (server is the source of truth).</summary>
public interface IMailStore
{
    Task<IReadOnlyList<MailFolder>> GetFoldersAsync(AccountId accountId, CancellationToken cancellationToken);

    /// <summary>The folders of every account, with their counters, read at once (each account's in navigation order).</summary>
    Task<IReadOnlyList<MailFolder>> GetAllFoldersAsync(CancellationToken cancellationToken);

    /// <summary>Replaces the folder list of an account; folders gone from the server lose their cache.</summary>
    Task<IReadOnlyList<MailFolder>> SaveFoldersAsync(AccountId accountId, IReadOnlyList<RemoteFolder> folders, CancellationToken cancellationToken);

    Task<FolderSyncState> GetSyncStateAsync(FolderId folderId, CancellationToken cancellationToken);

    /// <summary>
    /// People in the cache, most exchanged with first: senders count once per message, recipients of
    /// messages in the Sent folder three times (people one writes to matter most). At most <paramref name="limit"/>.
    /// </summary>
    Task<IReadOnlyList<Compose.Correspondent>> GetCorrespondentsAsync(int limit, CancellationToken cancellationToken);

    /// <summary>Marks every cached message of a folder read and clears its unread counter; returns how many changed.</summary>
    Task<int> MarkFolderReadLocallyAsync(FolderId folderId, CancellationToken cancellationToken);

    /// <summary>
    /// How many times this folder was changed on this device (read, unread, moved, deleted) since Shirmail started. A
    /// synchronization reads it before it asks the server: another value at the end means that the server's answer may be
    /// older than what the user has just done.
    /// </summary>
    long LocalChangesOf(FolderId folderId) => 0;

    /// <summary>Updates the badge counters of folders identified by path.</summary>
    Task UpdateCountsAsync(AccountId accountId, IReadOnlyDictionary<string, FolderCounts> counts, CancellationToken cancellationToken);

    /// <summary>
    /// Applies one synchronization pass atomically: on UIDVALIDITY change the old cache is dropped;
    /// messages are upserted by (folder, UIDVALIDITY, UID), flags updated, missing UIDs removed.
    /// </summary>
    Task ApplySyncAsync(FolderSyncBatch batch, CancellationToken cancellationToken);

    /// <summary>
    /// The new messages of the inbox of an account the user was not told about (<see cref="FolderSyncBatch.NewFrom"/>),
    /// with at most <paramref name="limit"/> of them to name. They stay so until <see cref="ForgetArrivalsAsync"/>.
    /// <paramref name="among"/>: these messages only (null: all).
    /// </summary>
    Task<Arrivals> GetArrivalsAsync(AccountId accountId, int limit, CancellationToken cancellationToken, IReadOnlyCollection<MessageKey>? among = null);

    /// <summary>The user was told about these messages, or must not be.</summary>
    Task ForgetArrivalsAsync(IReadOnlyCollection<MessageKey> messages, CancellationToken cancellationToken);

    /// <summary>One page of the messages of a folder, newest first; <paramref name="unreadOnly"/> keeps unread messages only.</summary>
    Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(FolderId folderId, int offset, int limit, bool unreadOnly, CancellationToken cancellationToken, MessageOrder order = MessageOrder.Newest);

    /// <summary>One page of the messages of several folders merged, newest first (the unified inbox).</summary>
    Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(IReadOnlyList<FolderId> folderIds, int offset, int limit, bool unreadOnly, CancellationToken cancellationToken, MessageOrder order = MessageOrder.Newest);

    /// <summary>
    /// The page that follows <paramref name="after"/> in the newest-first order of these folders: the same rows as
    /// <see cref="GetMessagesAsync(IReadOnlyList{FolderId}, int, int, bool, CancellationToken, MessageOrder)"/> at the
    /// offset of the row after it, read from the index on (folder, date, id) without walking the rows before.
    /// </summary>
    Task<IReadOnlyList<MessageSummary>> GetMessagesAfterAsync(IReadOnlyList<FolderId> folderIds, ListCursor after, int limit, bool unreadOnly, CancellationToken cancellationToken);

    /// <summary>The conversations that follow <paramref name="after"/> (the newest message of the last one shown), newest first.</summary>
    Task<IReadOnlyList<MessageSummary>> GetConversationsAfterAsync(IReadOnlyList<FolderId> folderIds, ListCursor after, int limit, bool unreadOnly, CancellationToken cancellationToken);

    /// <summary>
    /// One page of conversations of these folders, newest first: each newest message carries its <see cref="Conversation"/>.
    /// <paramref name="unreadOnly"/> keeps conversations with at least one unread message.
    /// </summary>
    Task<IReadOnlyList<MessageSummary>> GetConversationsAsync(IReadOnlyList<FolderId> folderIds, int offset, int limit, bool unreadOnly, CancellationToken cancellationToken);

    /// <summary>Every message of a conversation of an account, oldest first, each copy once (trash and spam excluded).</summary>
    Task<IReadOnlyList<MessageSummary>> GetConversationAsync(AccountId accountId, long threadId, CancellationToken cancellationToken);

    /// <summary>
    /// Among the <paramref name="limit"/> newest messages of a folder, those whose content is not cached
    /// yet and not above <paramref name="maxSize"/> bytes. Older messages are never chosen, so repeated
    /// passes never walk back through the history of the folder.
    /// </summary>
    Task<IReadOnlyList<MessageKey>> GetUncachedKeysAsync(FolderId folderId, int limit, long maxSize, CancellationToken cancellationToken);

    /// <summary>UIDs of cached messages of a folder whose threading headers are missing.</summary>
    Task<IReadOnlyList<uint>> GetUnthreadedUidsAsync(FolderId folderId, int limit, CancellationToken cancellationToken);

    /// <summary>UIDs (newest first) of cached messages whose kind was never read (cached before it was kept).</summary>
    Task<IReadOnlyList<uint>> GetUnclassifiedUidsAsync(FolderId folderId, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// The stacks of the cached messages a query reads, grouped by the cache itself with
    /// <see cref="MessageStacks.KeyOf"/>, whatever their number: totals and the newest message of each, in no
    /// order (snoozed messages and server search results are left out, as in the list).
    /// </summary>
    Task<IReadOnlyList<MessageStack>> GetStacksAsync(StackQuery query, CancellationToken cancellationToken);

    /// <summary>The newest messages of one stack and its senders (the latest first), each list cut at its limit.</summary>
    Task<StackDetails> GetStackDetailsAsync(StackQuery query, string key, int messages, int senders, CancellationToken cancellationToken);

    /// <summary>Every message of one stack, for an action on all of them.</summary>
    Task<IReadOnlyList<StackTarget>> GetStackTargetsAsync(StackQuery query, string key, CancellationToken cancellationToken);

    /// <summary>How many cached messages these folders give the Stacks page, without its filters.</summary>
    Task<StackCoverage> GetStackCoverageAsync(IReadOnlyList<FolderId> folderIds, CancellationToken cancellationToken);

    /// <summary>Keeps the kind and list read again from the server for messages already cached.</summary>
    Task ApplyClassificationAsync(FolderId folderId, IReadOnlyList<RemoteMessage> messages, CancellationToken cancellationToken);

    /// <summary>
    /// The Message-IDs a cached message refers to, oldest first, as stored from its References header (its
    /// In-Reply-To when it has none); empty when unknown. A reply carries them on, followed by the message's own ID.
    /// </summary>
    Task<IReadOnlyList<string>> GetReferencesAsync(MessageKey key, CancellationToken cancellationToken);

    /// <summary>Stores the conversation headers of cached messages and groups them into conversations.</summary>
    Task ApplyThreadingAsync(FolderId folderId, IReadOnlyList<RemoteMessage> messages, CancellationToken cancellationToken);

    /// <summary>Every UID cached for a folder (inside or outside its window), for one UIDVALIDITY.</summary>
    Task<IReadOnlySet<uint>> GetCachedUidsAsync(FolderId folderId, uint uidValidity, CancellationToken cancellationToken);

    /// <summary>Forgets cached messages moved away on the server by a clean-up (inside or outside the window).</summary>
    Task RemoveByUidsAsync(FolderId folderId, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken);

    /// <summary>Marks cached messages read after a clean-up marked them read on the server.</summary>
    Task SetSeenByUidsAsync(FolderId folderId, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken);

    /// <summary>Hides messages from their lists until <paramref name="until"/> (snooze).</summary>
    Task SnoozeAsync(IReadOnlyList<MessageKey> keys, DateTimeOffset until, CancellationToken cancellationToken) => SnoozeAsync(keys, until, false, cancellationToken);

    /// <summary>Snoozes messages; <paramref name="unlessReplied"/>: no reminder when someone else wrote in the conversation meanwhile.</summary>
    Task SnoozeAsync(IReadOnlyList<MessageKey> keys, DateTimeOffset until, bool unlessReplied, CancellationToken cancellationToken);

    /// <summary>The snoozed messages of an account that remind only if nobody replied.</summary>
    Task<IReadOnlySet<MessageKey>> GetSnoozesUnlessRepliedAsync(AccountId accountId, CancellationToken cancellationToken);

    /// <summary>Shows snoozed messages again; returns the ones that were snoozed.</summary>
    Task<IReadOnlyList<MessageKey>> UnsnoozeAsync(IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken);

    /// <summary>The snoozed messages of an account, with the time each one comes back.</summary>
    Task<IReadOnlyList<(MessageSummary Message, DateTimeOffset Until)>> GetSnoozedAsync(AccountId accountId, CancellationToken cancellationToken);

    /// <summary>
    /// Snoozed messages whose time has come (every account). Answered: the snooze asked to remind only if nobody
    /// replied, and someone else wrote in the conversation since it was set.
    /// </summary>
    Task<IReadOnlyList<(AccountId AccountId, MessageKey Key, bool Answered)>> GetDueSnoozesAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>When the next snoozed message comes back, of any account (null: none is snoozed).</summary>
    Task<DateTimeOffset?> GetNextSnoozeAsync(CancellationToken cancellationToken);

    Task<MessageSummary?> GetMessageAsync(MessageKey key, CancellationToken cancellationToken);

    /// <summary>
    /// The latest message of <paramref name="accountId"/> on this device whose Message-ID header is
    /// <paramref name="messageId"/> (a message moved to another folder keeps it, not its key), or null.
    /// </summary>
    Task<MessageSummary?> FindByMessageIdAsync(AccountId accountId, string messageId, CancellationToken cancellationToken);

    Task<MessageContent?> GetContentAsync(MessageKey key, CancellationToken cancellationToken);

    /// <summary>
    /// The latest message on this computer carrying the event <paramref name="uid"/> in its calendar part (an
    /// invitation received or sent, an update), or null.
    /// </summary>
    Task<MessageKey?> FindByCalendarUidAsync(string uid, CancellationToken cancellationToken);

    Task SaveContentAsync(MessageContent content, CancellationToken cancellationToken);

    /// <summary>What the messages kept for reading offline take on this device, per account (accounts with none are absent).</summary>
    Task<IReadOnlyList<StoredContent>> GetStoredContentAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Removes the contents kept for an account (the messages stay listed, and are read from the server again
    /// when opened); an invitation keeps its calendar part. Returns how many were removed.
    /// </summary>
    Task<int> RemoveStoredContentAsync(AccountId accountId, CancellationToken cancellationToken);

    /// <summary>
    /// Calendar parts of downloaded messages not looked at yet by <see cref="MarkCalendarPartsHandledAsync"/>,
    /// oldest first, at most <paramref name="limit"/>.
    /// </summary>
    Task<IReadOnlyList<ReceivedCalendarPart>> GetUnhandledCalendarPartsAsync(int limit, CancellationToken cancellationToken);

    /// <summary>Calendar parts looked at: they are not returned again.</summary>
    Task MarkCalendarPartsHandledAsync(IReadOnlyCollection<MessageKey> keys, CancellationToken cancellationToken);

    Task<MailFolder?> GetFolderAsync(FolderId folderId, CancellationToken cancellationToken);

    Task<MailFolder?> GetFolderByRoleAsync(AccountId accountId, SpecialFolder role, CancellationToken cancellationToken);

    /// <summary>Optimistic local update of flags; adjusts unread counters. Returns the messages actually changed.</summary>
    Task<IReadOnlyList<MessageSummary>> SetFlagsLocallyAsync(IReadOnlyList<MessageKey> keys, MessageMarks add, MessageMarks remove, CancellationToken cancellationToken);

    /// <summary>Removes messages from the local cache (moved or deleted); the server pass will confirm.</summary>
    Task RemoveLocallyAsync(IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken);

    Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken);

    /// <summary>
    /// A folder renamed or moved on the server: it and every folder below it take their new path, and keep their
    /// cached messages (the server keeps their UIDs when it keeps UIDVALIDITY; the next pass checks it).
    /// </summary>
    Task RenameFolderPathAsync(AccountId accountId, string oldPath, string newPath, string newName, CancellationToken cancellationToken);

    /// <summary>Folders the navigation shows unfolded (every account).</summary>
    Task<IReadOnlySet<FolderId>> GetExpandedFoldersAsync(CancellationToken cancellationToken);

    Task SetFolderExpandedAsync(FolderId folderId, bool expanded, CancellationToken cancellationToken);
}

public readonly record struct FolderCounts(int Total, int Unread);

/// <summary>
/// Where a list sorted newest first goes on: just after the row of this date and key (the key breaks ties), so that a
/// page deep in a large folder costs no more than the first one.
/// </summary>
public readonly record struct ListCursor(DateTimeOffset Date, MessageKey Key)
{
    /// <summary>Just after a row shown (for a conversation, its newest message).</summary>
    public static ListCursor After(MessageSummary row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new ListCursor(row.Date, row.Key);
    }
}

/// <summary>
/// What the cache holds of a folder. <paramref name="FlagsModSeq"/> is the server's modification sequence up to
/// which the flags of the whole window are known (0: unknown), the starting point of the next CHANGEDSINCE.
/// </summary>
public sealed record FolderSyncState(uint UidValidity, uint MaxUid, uint MinUid, int CachedCount, ulong FlagsModSeq = 0)
{
    /// <summary>Every message below this UID was read by a synchronization, even if none of them is left (0: not known).</summary>
    public uint ReadUpTo { get; init; }
}

/// <summary>
/// New messages to tell the user about: those still in the inbox, unread and not snoozed are counted, and the newest of
/// them given; <see cref="Keys"/> lists them all, with those that need no telling any more.
/// </summary>
public sealed record Arrivals(int Count, IReadOnlyList<MessageSummary> Newest, IReadOnlyList<MessageKey> Keys)
{
    public static Arrivals None { get; } = new(0, [], []);
}

/// <summary>
/// Result of one pass over a folder. <see cref="KnownWindow"/>, when present, lists the flags of
/// every server message with UID ≥ its <c>FromUid</c>: cached messages in that range that are
/// missing were expunged on the server. <see cref="KnownWindow.Pending"/> lists the UIDs changed locally
/// whose change is still in the queue: the cache keeps them as they are (no flicker back to the old state).
/// <see cref="FlagsModSeq"/>, when set, is saved as the folder's <see cref="FolderSyncState.FlagsModSeq"/>; when
/// null, the saved one is kept (or forgotten when the UIDVALIDITY changes).
/// </summary>
public sealed record FolderSyncBatch(
    FolderId FolderId,
    FolderStatus Status,
    IReadOnlyList<RemoteMessage> NewMessages,
    KnownWindow? KnownWindow)
{
    /// <summary>Messages found by a search on the server, older than the folder's window: kept, but outside it.</summary>
    public bool OutsideWindow { get; init; }

    /// <summary>The flags of the whole window are known as of this modification sequence (see <see cref="FolderSyncState.FlagsModSeq"/>).</summary>
    public ulong? FlagsModSeq { get; init; }

    /// <summary>
    /// Every message below this UID has now been read, by this pass or an earlier one: saved as
    /// <see cref="FolderSyncState.ReadUpTo"/>. Null: the pass did not look for new messages.
    /// </summary>
    public uint? ReadUpTo { get; init; }

    /// <summary>In an inbox, the unread messages from this UID on are new mail to tell the user about (null: none is).</summary>
    public uint? NewFrom { get; init; }

    /// <summary>
    /// The value of <see cref="IMailStore.LocalChangesOf"/> from before the server was asked. When the folder was changed
    /// on this device since, only the new messages are added: flags, removals, counters and <see cref="FlagsModSeq"/> are
    /// left to the next pass. Null: not checked.
    /// </summary>
    public long? LocalChanges { get; init; }
}

public sealed record KnownWindow(uint FromUid, IReadOnlyDictionary<uint, MessageMarks> Flags)
{
    public IReadOnlySet<uint> Pending { get; init; } = new HashSet<uint>();

    /// <summary>
    /// When set, <see cref="Flags"/> only lists the messages changed since the saved modification sequence, and this
    /// set lists every server UID ≥ <c>FromUid</c>: a cached message absent from it was expunged, one absent from
    /// <see cref="Flags"/> only keeps its flags.
    /// </summary>
    public IReadOnlySet<uint>? Present { get; init; }
}

/// <summary>How a message list is sorted.</summary>
public enum MessageOrder
{
    Newest,
    Oldest,
    Sender,
    Largest,
    UnreadFirst,
}

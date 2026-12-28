// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.Extensions.Logging;
using MimeKit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using DomainAddress = Shirmail.Domain.Mail.MailboxAddress;
using SpecialFolder = Shirmail.Domain.Mail.SpecialFolder;
using SearchQuery = MailKit.Search.SearchQuery;

namespace Shirmail.Infrastructure.Mail;

/// <summary>Opens authenticated MailKit IMAP sessions with Shirmail's TLS policy.</summary>
public sealed partial class MailKitImapSessionFactory : IImapSessionFactory
{
    private readonly MailConnectionOptions _options;
    private readonly ILogger<MailKitImapSessionFactory> _logger;

    public MailKitImapSessionFactory(MailConnectionOptions options, ILogger<MailKitImapSessionFactory> logger)
    {
        _options = options;
        _logger = logger;
    }

    public async Task<IImapSession> OpenAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        var client = new ImapClient();
        var tls = new SecureConnection(account.Incoming);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.ProbeTimeout);
        try
        {
            await MailKitConnector.ConnectAndAuthenticateAsync(client, account.Incoming, credentials, tls, _options.OperationTimeout, timeout.Token).ConfigureAwait(false);
            var elapsed = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            LogConnected(account.Id, elapsed);
            return new MailKitImapSession(client, tls, _options, _logger);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            throw;
        }
        catch (Exception ex) when (MailErrorMapper.IsExpected(ex))
        {
            client.Dispose();
            var outcome = MailErrorMapper.Classify(ex, tls, timeout.IsCancellationRequested);
            LogConnectFailed(account.Id, outcome, MailErrorMapper.Describe(ex));
            throw new MailServerException(outcome, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "IMAP session for account {AccountId} could not be opened: {Outcome} ({Detail})")]
    private partial void LogConnectFailed(AccountId accountId, ProbeOutcome outcome, string detail);

    [LoggerMessage(Level = LogLevel.Information, Message = "IMAP session for account {AccountId} opened in {Milliseconds} ms")]
    private partial void LogConnected(AccountId accountId, long milliseconds);
}

/// <summary>One authenticated IMAP connection; every operation maps failures to <see cref="MailServerException"/>.</summary>
internal sealed partial class MailKitImapSession : IImapSession
{
    private const int MaxTextChars = 1_000_000;
    private const long MaxInlineImageBytes = 2 * 1024 * 1024;
    private const long MaxInlineImagesBytes = 8 * 1024 * 1024;

    /// <summary>
    /// A message up to this size is downloaded whole in one request (BODY.PEEK[]) and read locally,
    /// instead of one request per part: each request costs a round trip to the server.
    /// </summary>
    internal const long WholeMessageMaxBytes = 512 * 1024;

    private static readonly HashSet<string> InlineImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp",
    };

    private const MessageSummaryItems EnvelopeItems =
        MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags
        | MessageSummaryItems.Size | MessageSummaryItems.BodyStructure | MessageSummaryItems.InternalDate
        | MessageSummaryItems.PreviewText | MessageSummaryItems.References;

    private readonly ImapClient _client;
    private readonly SecureConnection _tls;
    private readonly MailConnectionOptions _options;
    private readonly ILogger _logger;
    private IMailFolder? _open;

    static MailKitImapSession()
    {
        // Legacy charsets (windows-1252, iso-8859-15, ...) used by many mail clients.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    }

    /// <param name="tls">The TLS policy the connection was opened with: it tells a rejected certificate from other failures.</param>
    public MailKitImapSession(ImapClient client, SecureConnection tls, MailConnectionOptions options, ILogger logger)
    {
        _logger = logger;
        _client = client;
        _tls = tls;
        _options = options;
    }

    public Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var result = new List<RemoteFolder>();
        var advertised = new List<bool>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var inbox = _client.Inbox;
        result.Add(ToRemote(inbox));
        advertised.Add(true);
        seen.Add(inbox.FullName);

        foreach (var ns in _client.PersonalNamespaces)
        {
            var folders = await _client.GetFoldersAsync(ns, StatusItems.None, subscribedOnly: false, ct).ConfigureAwait(false);
            foreach (var folder in folders)
            {
                if (!folder.Exists || folder.Attributes.HasFlag(FolderAttributes.NonExistent) || !seen.Add(folder.FullName))
                {
                    continue;
                }

                result.Add(ToRemote(folder));
                advertised.Add((folder.Attributes & RoleAttributes) != 0);
            }
        }

        var roles = SpecialFolderDetector.OnePerRole([.. result.Select((f, i) => (f.Path, f.Delimiter, f.Role, advertised[i]))]);
        return (IReadOnlyList<RemoteFolder>)[.. result.Select((f, i) => f.Role == roles[i] ? f : f with { Role = roles[i] })];
    }, cancellationToken);

    public Task<string> CreateFolderAsync(string? parentPath, string name, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var parent = parentPath is null ? TopFolder() : await FolderAsync(parentPath, ct).ConfigureAwait(false);
        var created = await parent.CreateAsync(name, isMessageFolder: true, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The server did not return the folder it created.");
        await SubscribeQuietlyAsync(created, subscribe: true, ct).ConfigureAwait(false);
        return created.FullName;
    }, cancellationToken);

    public Task<string> RenameFolderAsync(string path, string? newParentPath, string newName, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        await CloseOpenAsync(ct).ConfigureAwait(false);
        var folder = await FolderAsync(path, ct).ConfigureAwait(false);
        var parent = newParentPath is null ? TopFolder() : await FolderAsync(newParentPath, ct).ConfigureAwait(false);
        if (folder.ParentFolder?.FullName == parent.FullName && folder.Name == newName)
        {
            // Already there (the top of an "INBOX." namespace is below INBOX): nothing to send.
            return folder.FullName;
        }

        await SubscribeQuietlyAsync(folder, subscribe: false, ct).ConfigureAwait(false);
        await folder.RenameAsync(parent, newName, ct).ConfigureAwait(false);
        await SubscribeQuietlyAsync(folder, subscribe: true, ct).ConfigureAwait(false);
        return folder.FullName;
    }, cancellationToken);

    public Task DeleteFolderAsync(string path, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        await CloseOpenAsync(ct).ConfigureAwait(false);
        var folder = await FolderAsync(path, ct).ConfigureAwait(false);
        await SubscribeQuietlyAsync(folder, subscribe: false, ct).ConfigureAwait(false);
        await folder.DeleteAsync(ct).ConfigureAwait(false);
        return true;
    }, cancellationToken);

    // The top of the personal namespace ("" on most servers, "INBOX." on some).
    private IMailFolder TopFolder() => _client.GetFolder(_client.PersonalNamespaces[0]);

    private async Task<IMailFolder> FolderAsync(string path, CancellationToken cancellationToken) =>
        path.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? _client.Inbox : await _client.GetFolderAsync(path, cancellationToken).ConfigureAwait(false);

    private async Task CloseOpenAsync(CancellationToken cancellationToken)
    {
        if (_open is { IsOpen: true } open)
        {
            await open.CloseAsync(expunge: false, cancellationToken).ConfigureAwait(false);
        }

        _open = null;
    }

    // Subscriptions only decide what other clients show: a server that refuses them does not stop the change.
    private async Task SubscribeQuietlyAsync(IMailFolder folder, bool subscribe, CancellationToken cancellationToken)
    {
        try
        {
            if (subscribe)
            {
                await folder.SubscribeAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await folder.UnsubscribeAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (ImapCommandException ex)
        {
            LogSubscriptionRefused(ex.Response);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Attachment of {Octets} encoded bytes downloaded in {Milliseconds} ms")]
    private partial void LogPartCopied(long octets, long milliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "IMAP subscription change refused ({Response}); the folder change goes on")]
    private partial void LogSubscriptionRefused(ImapCommandResponse response);
    public Task<IReadOnlyDictionary<string, FolderCounts>> GetCountsAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var result = new Dictionary<string, FolderCounts>(StringComparer.Ordinal);
        if (paths.Count > 1 && _client.Capabilities.HasFlag(ImapCapabilities.ListStatus))
        {
            await ListCountsAsync([.. paths], result, ct).ConfigureAwait(false);
        }

        foreach (var path in paths.Where(p => !result.ContainsKey(p)))
        {
            try
            {
                var folder = await _client.GetFolderAsync(path, ct).ConfigureAwait(false);
                await folder.StatusAsync(StatusItems.Count | StatusItems.Unread, ct).ConfigureAwait(false);
                result[path] = new FolderCounts(folder.Count, folder.Unread);
            }
            catch (Exception ex) when (ex is FolderNotFoundException or ImapCommandException)
            {
                // One unreadable folder must not fail the whole synchronization.
            }
        }

        return (IReadOnlyDictionary<string, FolderCounts>)result;
    }, cancellationToken);

    /// <summary>
    /// The counts of every folder in one answer (LIST-STATUS, RFC 5819) instead of a question for each: with dozens of
    /// folders, most of what a check exchanges. A folder the server left out, or could not describe, is not in the result.
    /// </summary>
    private async Task ListCountsAsync(HashSet<string> paths, Dictionary<string, FolderCounts> result, CancellationToken cancellationToken)
    {
        foreach (var ns in _client.PersonalNamespaces)
        {
            try
            {
                // UIDVALIDITY tells a folder that was described (never 0) from one that was only listed.
                foreach (var folder in await _client.GetFoldersAsync(ns, StatusItems.Count | StatusItems.Unread | StatusItems.UidValidity, subscribedOnly: false, cancellationToken).ConfigureAwait(false))
                {
                    if (folder.UidValidity != 0 && paths.Contains(folder.FullName))
                    {
                        result[folder.FullName] = new FolderCounts(folder.Count, folder.Unread);
                    }
                }
            }
            catch (ImapCommandException)
            {
                // Refused: the folders are asked for one by one.
            }
        }
    }

    public Task<FolderStatus> OpenFolderAsync(string path, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        if (_open is not null && _open.IsOpen)
        {
            await _open.CloseAsync(expunge: false, ct).ConfigureAwait(false);
        }

        var folder = path.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? _client.Inbox : await _client.GetFolderAsync(path, ct).ConfigureAwait(false);
        await folder.StatusAsync(StatusItems.Unread, ct).ConfigureAwait(false);
        var unread = folder.Unread;
        await folder.OpenAsync(FolderAccess.ReadOnly, ct).ConfigureAwait(false);
        _open = folder;
        return new FolderStatus(folder.UidValidity, folder.UidNext?.Id ?? 0, folder.Count, unread, folder.HighestModSeq);
    }, cancellationToken);

    public Task<uint> SelectForReadingAsync(string path, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        if (_open is { IsOpen: true } open && open.FullName.Equals(path, StringComparison.Ordinal))
        {
            return open.UidValidity;
        }

        var folder = path.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? _client.Inbox : await _client.GetFolderAsync(path, ct).ConfigureAwait(false);
        await folder.OpenAsync(FolderAccess.ReadOnly, ct).ConfigureAwait(false);
        _open = folder;
        return folder.UidValidity;
    }, cancellationToken);

    public Task<FolderStatus> OpenFolderForWriteAsync(string path, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        if (_open is not null && _open.IsOpen && (_open.FullName != path || _open.Access != FolderAccess.ReadWrite))
        {
            await _open.CloseAsync(expunge: false, ct).ConfigureAwait(false);
        }

        var folder = path.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? _client.Inbox : await _client.GetFolderAsync(path, ct).ConfigureAwait(false);
        if (!folder.IsOpen || folder.Access != FolderAccess.ReadWrite)
        {
            await folder.OpenAsync(FolderAccess.ReadWrite, ct).ConfigureAwait(false);
        }

        _open = folder;
        return new FolderStatus(folder.UidValidity, folder.UidNext?.Id ?? 0, folder.Count, folder.Unread, folder.HighestModSeq);
    }, cancellationToken);

    public Task StoreFlagsAsync(IReadOnlyList<uint> uids, MessageMarks add, MessageMarks remove, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var folder = RequireOpen();
        var ids = Ids(uids);
        if (ToMailKit(add) is var toAdd and not MailKit.MessageFlags.None)
        {
            await folder.AddFlagsAsync(ids, toAdd, silent: true, ct).ConfigureAwait(false);
        }

        if (ToMailKit(remove) is var toRemove and not MailKit.MessageFlags.None)
        {
            await folder.RemoveFlagsAsync(ids, toRemove, silent: true, ct).ConfigureAwait(false);
        }

        return true;
    }, cancellationToken);

    public Task MoveAsync(IReadOnlyList<uint> uids, string targetPath, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var folder = RequireOpen();
        var target = targetPath.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? _client.Inbox : await _client.GetFolderAsync(targetPath, ct).ConfigureAwait(false);
        // MailKit uses MOVE when available, otherwise COPY + \Deleted + UID EXPUNGE (UIDPLUS).
        await folder.MoveToAsync(Ids(uids), target, ct).ConfigureAwait(false);
        return true;
    }, cancellationToken);

    public Task DeletePermanentlyAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var folder = RequireOpen();

        // Without UIDPLUS only a global EXPUNGE exists, which could erase messages another client only marked
        // for deletion: the deletion is refused, never reported as done while the messages stay.
        if (!_client.Capabilities.HasFlag(ImapCapabilities.UidPlus))
        {
            throw new MailServerException(ProbeOutcome.ProtocolError);
        }

        var ids = Ids(uids);
        await folder.AddFlagsAsync(ids, MessageFlags.Deleted, silent: true, ct).ConfigureAwait(false);
        await folder.ExpungeAsync(ids, ct).ConfigureAwait(false);
        return true;
    }, cancellationToken);

    public Task AppendAsync(string path, byte[] mime, MessageMarks flags, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var folder = path.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? _client.Inbox : await _client.GetFolderAsync(path, ct).ConfigureAwait(false);
        using var stream = new MemoryStream(mime, writable: false);
        var message = await MimeMessage.LoadAsync(stream, ct).ConfigureAwait(false);
        await folder.AppendAsync(new AppendRequest(message, ToMailKit(flags)), ct).ConfigureAwait(false);
        return true;
    }, cancellationToken);

    public async Task<bool> CopyPartAsync(uint uid, string partSpecifier, Stream destination, CancellationToken cancellationToken)
    {
        var folder = RequireOpen();
        var part = await GuardAsync(async ct =>
        {
            var summaries = await folder.FetchAsync([new UniqueId(uid)], MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure, ct).ConfigureAwait(false);
            return summaries.FirstOrDefault()?.BodyParts.FirstOrDefault(p => p.PartSpecifier == partSpecifier);
        }, cancellationToken).ConfigureAwait(false);
        if (part is null)
        {
            return false;
        }

        // A large attachment gets the time to arrive at a slow pace (the client still cuts a silent connection).
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        return await GuardAsync(
            async ct =>
            {
                await CopyDecodedAsync(folder, new UniqueId(uid), part, destination, ct).ConfigureAwait(false);
                var elapsed = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                LogPartCopied(part.Octets, elapsed);
                return true;
            },
            cancellationToken,
            _options.TransferTimeout(part.Octets)).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<uint>> SearchUidsAsync(uint fromUid, uint toUid, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var folder = RequireOpen();
        var range = new UniqueIdRange(new UniqueId(Math.Max(1, fromUid)), toUid == uint.MaxValue ? UniqueId.MaxValue : new UniqueId(toUid));
        var uids = await folder.SearchAsync(SearchQuery.Uids(range), ct).ConfigureAwait(false);
        return (IReadOnlyList<uint>)[.. uids.Select(u => u.Id).Where(u => u >= fromUid && u <= toUid)];
    }, cancellationToken);

    /// <summary>
    /// The terms of a search, for IMAP SEARCH: each field to its key (TEXT, FROM, TO, CC, SUBJECT), an
    /// exclusion to NOT. IMAP has no wildcard and matches substrings: "ma*son" requires "ma" and "son",
    /// a superset that the local search then narrows down.
    /// </summary>
    internal static SearchQuery WithTerms(SearchQuery query, IEnumerable<Application.Mail.SearchTerm> terms)
    {
        foreach (var term in terms)
        {
            SearchQuery? part = null;
            foreach (var fragment in term.Fragments)
            {
                var key = term.Field switch
                {
                    Application.Mail.SearchField.From => SearchQuery.FromContains(fragment),
                    Application.Mail.SearchField.To => SearchQuery.ToContains(fragment),
                    Application.Mail.SearchField.Cc => SearchQuery.CcContains(fragment),
                    Application.Mail.SearchField.Subject => SearchQuery.SubjectContains(fragment),
                    _ => SearchQuery.MessageContains(fragment),
                };
                part = part is null ? key : part.And(key);
            }

            if (part is not null)
            {
                query = query.And(term.Negated ? SearchQuery.Not(part) : part);
            }
        }

        return query;
    }

    public Task<IReadOnlyList<uint>> SearchTextAsync(IReadOnlyList<Application.Mail.SearchTerm> terms, bool unreadOnly, bool flaggedOnly, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        ArgumentNullException.ThrowIfNull(terms);
        var folder = RequireOpen();
        var query = WithTerms(SearchQuery.All, terms);

        if (unreadOnly)
        {
            query = query.And(SearchQuery.NotSeen);
        }

        if (flaggedOnly)
        {
            query = query.And(SearchQuery.Flagged);
        }

        var uids = await folder.SearchAsync(query, ct).ConfigureAwait(false);
        return (IReadOnlyList<uint>)[.. uids.Select(u => u.Id)];
    }, cancellationToken);
    public Task<IReadOnlyList<uint>> SearchAsync(Application.Mail.MailSearch criteria, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        ArgumentNullException.ThrowIfNull(criteria);
        var folder = RequireOpen();
        var query = WithTerms(SearchQuery.All, criteria.Terms);

        if (!string.IsNullOrWhiteSpace(criteria.From))
        {
            query = query.And(SearchQuery.FromContains(criteria.From.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(criteria.Subject))
        {
            query = query.And(SearchQuery.SubjectContains(criteria.Subject.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(criteria.To))
        {
            query = query.And(SearchQuery.ToContains(criteria.To.Trim()));
        }

        if (criteria.Before is { } before)
        {
            query = query.And(SearchQuery.DeliveredBefore(before.UtcDateTime.Date));
        }

        if (criteria.LargerThan is { } larger)
        {
            query = query.And(SearchQuery.LargerThan((int)Math.Clamp(larger, 0, int.MaxValue)));
        }

        if (criteria.UnreadOnly)
        {
            query = query.And(SearchQuery.NotSeen);
        }

        if (criteria.ReadOnly)
        {
            query = query.And(SearchQuery.Seen);
        }

        if (criteria.FlaggedOnly)
        {
            query = query.And(SearchQuery.Flagged);
        }
        else if (criteria.ExcludeFlagged)
        {
            query = query.And(SearchQuery.NotFlagged);
        }

        var uids = await folder.SearchAsync(query, ct).ConfigureAwait(false);
        return (IReadOnlyList<uint>)[.. uids.Select(u => u.Id)];
    }, cancellationToken);

    private static readonly HeaderId[] UnsubscribeHeaders = [HeaderId.ListUnsubscribe, HeaderId.ListUnsubscribePost];

    // Headers that tell the kind of mail (a list, a newsletter, an automatic sending): a few short lines per message.
    private static readonly HeaderId[] KindHeaders = [HeaderId.ListId, HeaderId.ListPost, HeaderId.ListUnsubscribe, HeaderId.AutoSubmitted, HeaderId.Precedence];

    /// <summary>The List-Unsubscribe header as kept: trimmed, bounded, null when empty.</summary>
    private static string? Unsubscribe(string? header) =>
        string.IsNullOrWhiteSpace(header) ? null : header.Trim() is { Length: <= 4096 } kept ? kept : null;

    public Task<IReadOnlyList<Application.Mail.MessageDigest>> FetchDigestsAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        ArgumentNullException.ThrowIfNull(uids);
        var folder = RequireOpen();
        var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Size | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate)
        {
            Headers = new HeaderSet(UnsubscribeHeaders),
        };
        var summaries = await folder.FetchAsync([.. uids.Select(u => new UniqueId(u))], request, ct).ConfigureAwait(false);
        return (IReadOnlyList<Application.Mail.MessageDigest>)[.. summaries.Select(s =>
        {
            var sender = s.Envelope?.From?.Mailboxes.FirstOrDefault();
            var unsubscribe = s.Headers?[HeaderId.ListUnsubscribe];
            var post = s.Headers?[HeaderId.ListUnsubscribePost];
            return new Application.Mail.MessageDigest(
                s.UniqueId.Id,
                sender is null ? null : ToAddress(sender),
                s.Envelope?.Date ?? s.InternalDate ?? DateTimeOffset.MinValue,
                (long)(s.Size ?? 0),
                ToFlags(s.Flags),
                MessageText.StripInvisibleControls(s.Envelope?.Subject ?? string.Empty).Trim())
            {
                ListUnsubscribe = string.IsNullOrWhiteSpace(unsubscribe) ? null : unsubscribe.Trim(),
                OneClickUnsubscribe = IsOneClick(post, unsubscribe),
            };
        })];
    }, cancellationToken);

    /// <summary>
    /// RFC 8058: one-click unsubscribe is offered when List-Unsubscribe-Post is exactly
    /// <c>List-Unsubscribe=One-Click</c> and List-Unsubscribe holds an HTTPS link.
    /// </summary>
    internal static bool IsOneClick(string? post, string? unsubscribe) =>
        string.Equals(post?.Trim(), "List-Unsubscribe=One-Click", StringComparison.OrdinalIgnoreCase)
        && unsubscribe is not null
        && unsubscribe.Split(',').Any(link => link.Trim().StartsWith("<https://", StringComparison.OrdinalIgnoreCase));

    public Task<Application.Mail.MailQuota?> GetQuotaAsync(CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        if (!_client.Capabilities.HasFlag(ImapCapabilities.Quota))
        {
            return (Application.Mail.MailQuota?)null;
        }

        var quota = await _client.Inbox.GetQuotaAsync(ct).ConfigureAwait(false);
        return quota.StorageLimit is { } limit && quota.CurrentStorageSize is { } used
            ? new Application.Mail.MailQuota((long)used * 1024, (long)limit * 1024)
            : null;
    }, cancellationToken);
    public Task<IReadOnlyDictionary<uint, MessageMarks>> FetchFlagsAsync(uint fromUid, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var folder = RequireOpen();
        var result = new Dictionary<uint, MessageMarks>();
        if (folder.Count == 0)
        {
            return (IReadOnlyDictionary<uint, MessageMarks>)result;
        }

        var range = new UniqueIdRange(new UniqueId(Math.Max(1, fromUid)), UniqueId.MaxValue);
        var summaries = await folder.FetchAsync(range, MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, ct).ConfigureAwait(false);
        foreach (var summary in summaries)
        {
            // "n:*" always returns the last message even when its UID is below n.
            if (summary.UniqueId.Id >= fromUid)
            {
                result[summary.UniqueId.Id] = ToFlags(summary.Flags);
            }
        }

        return (IReadOnlyDictionary<uint, MessageMarks>)result;
    }, cancellationToken);

    /// <summary>
    /// <c>UID FETCH n:* (UID FLAGS) (CHANGEDSINCE m)</c>; the whole window when the folder keeps no modification
    /// sequences (NOMODSEQ, or a server without CONDSTORE).
    /// </summary>
    public Task<IReadOnlyDictionary<uint, MessageMarks>> FetchFlagsChangedSinceAsync(uint fromUid, ulong modSeq, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var folder = RequireOpen();
        if (modSeq == 0 || folder.HighestModSeq == 0 || !folder.Supports(FolderFeature.ModSequences))
        {
            return await FetchFlagsAsync(fromUid, ct).ConfigureAwait(false);
        }

        var result = new Dictionary<uint, MessageMarks>();
        if (folder.Count == 0)
        {
            return result;
        }

        var range = new UniqueIdRange(new UniqueId(Math.Max(1, fromUid)), UniqueId.MaxValue);
        var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags) { ChangedSince = modSeq };
        foreach (var summary in await folder.FetchAsync(range, request, ct).ConfigureAwait(false))
        {
            // "n:*" always returns the last message even when its UID is below n.
            if (summary.UniqueId.Id >= fromUid)
            {
                result[summary.UniqueId.Id] = ToFlags(summary.Flags);
            }
        }

        return (IReadOnlyDictionary<uint, MessageMarks>)result;
    }, cancellationToken);

    public Task<IReadOnlyList<RemoteMessage>> FetchMessagesAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        if (uids.Count == 0)
        {
            return (IReadOnlyList<RemoteMessage>)[];
        }

        var folder = RequireOpen();
        var request = new FetchRequest(EnvelopeItems) { Headers = new HeaderSet(KindHeaders) };
        var summaries = await folder.FetchAsync([.. uids.Select(u => new UniqueId(u))], request, ct).ConfigureAwait(false);
        return (IReadOnlyList<RemoteMessage>)[.. summaries.Select(ToRemote)];
    }, cancellationToken);

    public Task<IReadOnlyList<HeaderField>?> FetchHeadersAsync(uint uid, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var folder = RequireOpen();
        HeaderList headers;
        try
        {
            headers = await folder.GetHeadersAsync(new UniqueId(uid), ct).ConfigureAwait(false);
        }
        catch (MessageNotFoundException)
        {
            return null;
        }

        return (IReadOnlyList<HeaderField>?)[.. headers.Select(ToHeaderField)];
    }, cancellationToken);

    /// <summary>A header as received: the raw text keeps its folding (RFC 5322), the value is unfolded and decoded.</summary>
    internal static HeaderField ToHeaderField(Header header)
    {
        var raw = System.Text.Encoding.UTF8.GetString(header.RawField) + ":" + System.Text.Encoding.UTF8.GetString(header.RawValue);
        return new HeaderField(header.Field, header.Value ?? string.Empty, raw.TrimEnd('\r', '\n'));
    }

    public Task<RemoteContent?> FetchContentAsync(uint uid, long knownSize, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var folder = RequireOpen();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        // Small message: one request (BODY.PEEK[]), everything read locally; the part numbers of its
        // attachments are asked only if one is saved or forwarded. Its size is the one known from the
        // list, else the one given by the structure.
        if (knownSize is > 0 and <= WholeMessageMaxBytes && await WholeContentAsync(folder, new UniqueId(uid), started, ct).ConfigureAwait(false) is { } known)
        {
            return known;
        }

        var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure | MessageSummaryItems.Envelope | MessageSummaryItems.Size)
        {
            Headers = new HeaderSet(UnsubscribeHeaders),
        };
        var summaries = await folder.FetchAsync([new UniqueId(uid)], request, ct).ConfigureAwait(false);
        var summary = summaries.FirstOrDefault();
        if (summary is null)
        {
            return null;
        }

        if (ProtectionOf(summary.Body?.ContentType) is not MessageProtection.None and var protection
            && await ProtectedContentAsync(folder, summary.UniqueId, protection, summary.Size ?? knownSize, ct).ConfigureAwait(false) is { } kept)
        {
            return kept;
        }

        if (knownSize <= 0 && summary.Size is { } size && size <= WholeMessageMaxBytes
            && await WholeContentAsync(folder, summary.UniqueId, started, ct).ConfigureAwait(false) is { } small)
        {
            return small;
        }

        var structure = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        var step = System.Diagnostics.Stopwatch.GetTimestamp();
        string? rawHtml = null;
        string? text = null;
        TimeSpan download, images = default;
        IReadOnlyDictionary<string, string> inline = new Dictionary<string, string>();
        if (summary.HtmlBody is { } htmlPart)
        {
            rawHtml = await DownloadTextAsync(folder, summary.UniqueId, htmlPart, ct).ConfigureAwait(false);
            download = System.Diagnostics.Stopwatch.GetElapsedTime(step);
            step = System.Diagnostics.Stopwatch.GetTimestamp();
            inline = await DownloadInlineImagesAsync(folder, summary, ct).ConfigureAwait(false);
            images = System.Diagnostics.Stopwatch.GetElapsedTime(step);
        }
        else
        {
            download = System.Diagnostics.Stopwatch.GetElapsedTime(step);
        }

        if (summary.TextBody is { } textPart)
        {
            text = await DownloadTextAsync(folder, summary.UniqueId, textPart, ct).ConfigureAwait(false);
        }

        // An invitation (iMIP): its calendar part, kept for the reading pane.
        string? calendar = null;
        if (summary.BodyParts.OfType<BodyPartText>().FirstOrDefault(p => p.ContentType.IsMimeType("text", "calendar") && p.Octets <= MaxCalendarBytes) is { } calendarPart)
        {
            calendar = await DownloadTextAsync(folder, summary.UniqueId, calendarPart, ct).ConfigureAwait(false);
        }

        return Finish(
            started,
            "by part",
            structure,
            download,
            rawHtml,
            text,
            inline,
            summary.Envelope?.Cc?.Mailboxes.Select(ToAddress).ToList() ?? [],
            ServerAttachments(summary, rawHtml),
            images) with { Calendar = calendar, ListUnsubscribe = Unsubscribe(summary.Headers?[HeaderId.ListUnsubscribe]), OneClickUnsubscribe = IsOneClick(summary.Headers?[HeaderId.ListUnsubscribePost], summary.Headers?[HeaderId.ListUnsubscribe]) };
    }, cancellationToken);

    /// <summary>
    /// The content of a small message from one request (BODY.PEEK[]: never marks it read), read locally.
    /// Null when the server does not return it: the caller then reads part by part.
    /// </summary>
    private async Task<RemoteContent?> WholeContentAsync(IMailFolder folder, UniqueId uid, long started, CancellationToken cancellationToken)
    {
        using var message = await folder.GetMessageAsync(uid, cancellationToken).ConfigureAwait(false);
        if (message is null)
        {
            return null;
        }

        if (ProtectionOf(message.Body?.ContentType) is not MessageProtection.None and var protection
            && await ProtectedContentAsync(folder, uid, protection, 0, cancellationToken).ConfigureAwait(false) is { } kept)
        {
            return kept;
        }

        return Finish(
            started,
            "in one request",
            default,
            System.Diagnostics.Stopwatch.GetElapsedTime(started),
            message.HtmlBody,
            message.TextBody,
            InlineImagesOf(message),
            [.. message.Cc.Mailboxes.Select(ToAddress)],
            AttachmentsOf(message)) with { Calendar = CalendarOf(message), ListUnsubscribe = Unsubscribe(message.Headers[HeaderId.ListUnsubscribe]), OneClickUnsubscribe = IsOneClick(message.Headers[HeaderId.ListUnsubscribePost], message.Headers[HeaderId.ListUnsubscribe]) };
    }

    /// <summary>S/MIME protection of a message, from the type of its whole body (never from a part deeper inside).</summary>
    internal static MessageProtection ProtectionOf(ContentType? type)
    {
        if (type is null)
        {
            return MessageProtection.None;
        }

        if (type.IsMimeType("multipart", "signed"))
        {
            var protocol = type.Parameters["protocol"] ?? string.Empty;
            return protocol.Contains("pkcs7-signature", StringComparison.OrdinalIgnoreCase) ? MessageProtection.SignedOnly : MessageProtection.None;
        }

        if (type.IsMimeType("application", "pkcs7-mime") || type.IsMimeType("application", "x-pkcs7-mime"))
        {
            return string.Equals(type.Parameters["smime-type"], "signed-data", StringComparison.OrdinalIgnoreCase)
                ? MessageProtection.SignedOnly
                : MessageProtection.Encrypted;
        }

        return MessageProtection.None;
    }

    /// <summary>
    /// A signed or encrypted message: its original bytes, untouched (BODY.PEEK[]: never marks it read), for the signature
    /// to be checked and the content decrypted when it is shown. Null when it is larger than S/MIME reading allows: it is
    /// then read like any other message, its signature unchecked.
    /// </summary>
    private static async Task<RemoteContent?> ProtectedContentAsync(IMailFolder folder, UniqueId uid, MessageProtection protection, long knownSize, CancellationToken cancellationToken)
    {
        if (knownSize > Smime.MimeKitSmime.MaxProtectedBytes)
        {
            return null;
        }

        using var stream = await folder.GetStreamAsync(uid, cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > Smime.MimeKitSmime.MaxProtectedBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return new RemoteContent(string.Empty, false, [], [])
        {
            Protection = protection,
            ProtectedMime = buffer.ToArray(),
        };
    }

    public Task<IReadOnlyList<AttachmentInfo>> FetchAttachmentsAsync(uint uid, CancellationToken cancellationToken) => GuardAsync(async ct =>
    {
        var summaries = await RequireOpen().FetchAsync([new UniqueId(uid)], MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure, ct).ConfigureAwait(false);
        return summaries.FirstOrDefault() is { } summary ? ServerAttachments(summary) : (IReadOnlyList<AttachmentInfo>)[];
    }, cancellationToken);

    private static IReadOnlyList<AttachmentInfo> ServerAttachments(IMessageSummary summary, string? html = null) =>
        [.. MessageAttachments.Of(summary.Body, html).Select(a => new AttachmentInfo(SafeFileName(a.FileName ?? a.ContentType.Name), a.ContentType.MimeType, a.Octets, a.PartSpecifier))];

    /// <summary>Attachments of a parsed message, in message order, without part specifiers (decoded sizes).</summary>
    internal static IReadOnlyList<AttachmentInfo> AttachmentsOf(MimeMessage message)
    {
        var attachments = new List<AttachmentInfo>();
        foreach (var entity in MessageAttachments.Of(message))
        {
            // Only the decoded size is needed: counted, never kept in memory.
            using var buffer = new MimeKit.IO.MeasuringStream();
            string? name;
            if (entity is MimePart part)
            {
                part.Content?.DecodeTo(buffer);
                name = part.FileName ?? part.ContentType.Name;
            }
            else
            {
                (entity as MessagePart)?.Message?.WriteTo(buffer);
                name = entity.ContentDisposition?.FileName ?? entity.ContentType.Name;
            }

            attachments.Add(new AttachmentInfo(SafeFileName(name), entity.ContentType.MimeType, buffer.Length, null));
        }

        return attachments;
    }

    /// <summary>Sanitizes the HTML, derives the text when the message has none, and logs the timings.</summary>
    private RemoteContent Finish(
        long started,
        string mode,
        TimeSpan structure,
        TimeSpan download,
        string? rawHtml,
        string? text,
        IReadOnlyDictionary<string, string> inline,
        IReadOnlyList<DomainAddress> cc,
        IReadOnlyList<AttachmentInfo> attachments,
        TimeSpan images = default)
    {
        var step = System.Diagnostics.Stopwatch.GetTimestamp();
        var content = SafeContent(rawHtml, text, inline, cc, attachments);
        var sanitize = System.Diagnostics.Stopwatch.GetElapsedTime(step);
        var total = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        LogContentTimes(mode, (long)structure.TotalMilliseconds, (long)download.TotalMilliseconds, (long)images.TotalMilliseconds, (long)sanitize.TotalMilliseconds, total, rawHtml?.Length ?? 0);
        return content;
    }

    /// <summary>The safe content of a message: HTML sanitized (untrusted, rendered without scripts, nothing fetched), text derived when missing.</summary>
    internal static RemoteContent SafeContent(string? rawHtml, string? text, IReadOnlyDictionary<string, string> inline, IReadOnlyList<DomainAddress> cc, IReadOnlyList<AttachmentInfo> attachments)
    {
        var safeHtml = rawHtml is null ? null : HtmlMailSanitizer.Sanitize(rawHtml, inline);
        text ??= rawHtml is not null ? HtmlTextConverter.Convert(rawHtml) : string.Empty;
        return new RemoteContent(Truncate(MessageText.StripInvisibleControls(text)), rawHtml is not null, cc, attachments, safeHtml?.Html, safeHtml?.BlockedRemoteImages ?? 0);
    }

    /// <summary>The safe content of a parsed message (also the inner message of a signed or decrypted one).</summary>
    internal static RemoteContent ContentOf(MimeMessage message) =>
        SafeContent(message.HtmlBody, message.TextBody, InlineImagesOf(message), [.. message.Cc.Mailboxes.Select(ToAddress)], AttachmentsOf(message))
            with { Calendar = CalendarOf(message), ListUnsubscribe = Unsubscribe(message.Headers[HeaderId.ListUnsubscribe]), OneClickUnsubscribe = IsOneClick(message.Headers[HeaderId.ListUnsubscribePost], message.Headers[HeaderId.ListUnsubscribe]) };

    [LoggerMessage(Level = LogLevel.Information, Message = "Message content fetched {Mode} in {Total} ms (structure {Structure} ms, download {Download} ms, inline images {Images} ms, sanitizing {Sanitize} ms, {HtmlChars} HTML chars)")]
    private partial void LogContentTimes(string mode, long structure, long download, long images, long sanitize, long total, int htmlChars);

    /// <summary>Largest calendar part kept (an invitation is a few kilobytes).</summary>
    private const int MaxCalendarBytes = 1024 * 1024;

    /// <summary>
    /// The calendar part of an invitation (text/calendar, else an .ics file), or null. Untrusted: it is only
    /// read by the iCalendar parser, never shown as is.
    /// </summary>
    internal static string? CalendarOf(MimeMessage message)
    {
        var part = message.BodyParts.OfType<MimePart>().FirstOrDefault(p => p.ContentType.IsMimeType("text", "calendar"))
            ?? message.BodyParts.OfType<MimePart>().FirstOrDefault(p => p.ContentType.IsMimeType("application", "ics")
                || (p.FileName?.EndsWith(".ics", StringComparison.OrdinalIgnoreCase) ?? false));
        if (part?.Content is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        part.Content.DecodeTo(buffer);
        if (buffer.Length > MaxCalendarBytes)
        {
            return null;
        }

        var charset = part.ContentType.Charset is { Length: > 0 } name ? name : "utf-8";
        System.Text.Encoding encoding;
        try
        {
            encoding = System.Text.Encoding.GetEncoding(charset);
        }
        catch (ArgumentException)
        {
            encoding = System.Text.Encoding.UTF8;
        }

        return encoding.GetString(buffer.ToArray());
    }

    /// <summary>Raster images of a parsed message referenced by Content-ID, as data URIs (same limits as part by part).</summary>
    internal static IReadOnlyDictionary<string, string> InlineImagesOf(MimeMessage message)
    {
        var images = new Dictionary<string, string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var part in message.BodyParts.OfType<MimePart>())
        {
            if (string.IsNullOrWhiteSpace(part.ContentId) || !InlineImageTypes.Contains(part.ContentType.MimeType) || part.Content is null)
            {
                continue;
            }

            using var buffer = new MemoryStream();
            part.Content.DecodeTo(buffer);
            if (buffer.Length > MaxInlineImageBytes || total + buffer.Length > MaxInlineImagesBytes)
            {
                continue;
            }

            total += buffer.Length;
            images[HtmlMailSanitizer.NormalizeContentId(part.ContentId)] =
                $"data:{part.ContentType.MimeType.ToLowerInvariant()};base64,{Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length)}";
        }

        return images;
    }

    /// <summary>Raster images embedded in the message (cid: links), as data URIs; SVG is excluded (it can carry scripts).</summary>
    private static async Task<IReadOnlyDictionary<string, string>> DownloadInlineImagesAsync(IMailFolder folder, IMessageSummary summary, CancellationToken cancellationToken)
    {
        var images = new Dictionary<string, string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var part in summary.BodyParts.OfType<BodyPartBasic>())
        {
            if (string.IsNullOrWhiteSpace(part.ContentId) || !InlineImageTypes.Contains(part.ContentType.MimeType)
                || part.Octets > MaxInlineImageBytes * 7 / 5 || total >= MaxInlineImagesBytes)
            {
                continue;
            }

            using var buffer = new MemoryStream();
            // Limits on the decoded size; an image cut by the limit is not shown at all (never half of it).
            if (!await CopyDecodedAsync(folder, summary.UniqueId, part, buffer, cancellationToken, MaxInlineImageBytes).ConfigureAwait(false)
                || total + buffer.Length > MaxInlineImagesBytes)
            {
                continue;
            }

            total += buffer.Length;
            images[HtmlMailSanitizer.NormalizeContentId(part.ContentId)] =
                $"data:{part.ContentType.MimeType.ToLowerInvariant()};base64,{Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length)}";
        }

        return images;
    }

    public async Task<bool> IsAliveAsync(CancellationToken cancellationToken)
    {
        if (!_client.IsConnected || !_client.IsAuthenticated)
        {
            return false;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await _client.NoOpAsync(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (MailErrorMapper.IsExpected(ex))
        {
            return false;
        }
    }

    public async Task<InboxWait> WaitForInboxChangeAsync(InboxWatch watch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(watch);
        if (!_client.Capabilities.HasFlag(ImapCapabilities.Idle))
        {
            return new InboxWait(InboxChange.Unsupported);
        }

        // Opened again each time: a folder left open keeps the counters of the moment it was opened.
        var inbox = _client.Inbox;
        var found = await GuardAsync(
            async ct =>
            {
                if (_open is { IsOpen: true } open)
                {
                    await open.CloseAsync(expunge: false, ct).ConfigureAwait(false);
                }

                await inbox.OpenAsync(FolderAccess.ReadOnly, ct).ConfigureAwait(false);
                _open = inbox;
                return inbox.UidNext is { } next ? new InboxMark(inbox.UidValidity, next.Id) : null;
            },
            cancellationToken).ConfigureAwait(false);
        if (found is not null && watch.Known is { } known && (known.UidValidity != found.UidValidity || found.UidNext > known.UidNext))
        {
            return new InboxWait(InboxChange.Changed, found);
        }

        using var changed = new CancellationTokenSource();
        void OnCount(object? sender, EventArgs e) => changed.Cancel();
        void OnExpunge(object? sender, MessageEventArgs e) => changed.Cancel();
        void OnFlags(object? sender, MessageFlagsChangedEventArgs e) => changed.Cancel();
        inbox.CountChanged += OnCount;
        inbox.MessageExpunged += OnExpunge;
        inbox.MessageFlagsChanged += OnFlags;
        try
        {
            // "done" ends IDLE cleanly (DONE sent) on a change or to renew it; "answer" drops the connection.
            using var answer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var done = CancellationTokenSource.CreateLinkedTokenSource(changed.Token, watch.Renew);
            using var ending = done.Token.Register(() =>
            {
                watch.Woken?.Invoke();
                answer.CancelAfter(_options.IdleAnswerTimeout);
            });
            done.CancelAfter(watch.RenewEvery);
            watch.Waiting?.Invoke();
            await _client.IdleAsync(done.Token, answer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (MailErrorMapper.IsExpected(ex))
        {
            var outcome = MailErrorMapper.Classify(ex, _tls, timedOut: false);
            throw new MailServerException(outcome, ex);
        }
        finally
        {
            inbox.CountChanged -= OnCount;
            inbox.MessageExpunged -= OnExpunge;
            inbox.MessageFlagsChanged -= OnFlags;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new InboxWait(changed.IsCancellationRequested ? InboxChange.Changed : InboxChange.None, found);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _client.DisconnectAsync(quit: true, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (MailErrorMapper.IsExpected(ex))
        {
            // Best effort: the connection is dropped anyway.
        }
        finally
        {
            _client.Dispose();
        }
    }

    internal static MailKit.MessageFlags ToMailKit(MessageMarks marks)
    {
        var result = MailKit.MessageFlags.None;
        if (marks.HasFlag(MessageMarks.Seen))
        {
            result |= MailKit.MessageFlags.Seen;
        }

        if (marks.HasFlag(MessageMarks.Flagged))
        {
            result |= MailKit.MessageFlags.Flagged;
        }

        if (marks.HasFlag(MessageMarks.Answered))
        {
            result |= MailKit.MessageFlags.Answered;
        }

        if (marks.HasFlag(MessageMarks.Draft))
        {
            result |= MailKit.MessageFlags.Draft;
        }

        if (marks.HasFlag(MessageMarks.Deleted))
        {
            result |= MailKit.MessageFlags.Deleted;
        }

        return result;
    }

    private static List<UniqueId> Ids(IReadOnlyList<uint> uids) => [.. uids.Select(u => new UniqueId(u))];

    internal static MessageMarks ToFlags(MailKit.MessageFlags? flags)
    {
        var value = flags ?? MailKit.MessageFlags.None;
        var result = Domain.Mail.MessageMarks.None;
        if (value.HasFlag(MailKit.MessageFlags.Seen))
        {
            result |= Domain.Mail.MessageMarks.Seen;
        }

        if (value.HasFlag(MailKit.MessageFlags.Flagged))
        {
            result |= Domain.Mail.MessageMarks.Flagged;
        }

        if (value.HasFlag(MailKit.MessageFlags.Answered))
        {
            result |= Domain.Mail.MessageMarks.Answered;
        }

        if (value.HasFlag(MailKit.MessageFlags.Draft))
        {
            result |= Domain.Mail.MessageMarks.Draft;
        }

        if (value.HasFlag(MailKit.MessageFlags.Deleted))
        {
            result |= Domain.Mail.MessageMarks.Deleted;
        }

        return result;
    }

    internal static string SafeFileName(string? name)
    {
        var raw = MessageText.StripInvisibleControls(name);
        var leaf = raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        var cleaned = new string([.. leaf.Where(c => !Path.GetInvalidFileNameChars().Contains(c) && c != ':')]).Trim().TrimEnd('.');
        return cleaned.Length == 0 ? "attachment" : (cleaned.Length > 180 ? cleaned[..180] : cleaned);
    }

    private const FolderAttributes RoleAttributes = FolderAttributes.Sent | FolderAttributes.Drafts | FolderAttributes.Junk | FolderAttributes.Trash
        | FolderAttributes.Archive | FolderAttributes.All | FolderAttributes.Flagged;

    private static RemoteFolder ToRemote(IMailFolder folder)
    {
        var attributes = folder.Attributes;
        var role = attributes switch
        {
            _ when folder.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase) || attributes.HasFlag(FolderAttributes.Inbox) => SpecialFolder.Inbox,
            _ when attributes.HasFlag(FolderAttributes.Sent) => SpecialFolder.Sent,
            _ when attributes.HasFlag(FolderAttributes.Drafts) => SpecialFolder.Drafts,
            _ when attributes.HasFlag(FolderAttributes.Junk) => SpecialFolder.Junk,
            _ when attributes.HasFlag(FolderAttributes.Trash) => SpecialFolder.Trash,
            _ when attributes.HasFlag(FolderAttributes.Archive) => SpecialFolder.Archive,
            _ when attributes.HasFlag(FolderAttributes.All) => SpecialFolder.All,
            _ when attributes.HasFlag(FolderAttributes.Flagged) => SpecialFolder.Flagged,
            _ => SpecialFolderDetector.Detect(folder.FullName, folder.Name),
        };
        var delimiter = folder.DirectorySeparator == '\0' ? (char?)null : folder.DirectorySeparator;
        return new RemoteFolder(folder.FullName, MessageText.StripInvisibleControls(folder.Name), delimiter, role, !attributes.HasFlag(FolderAttributes.NoSelect));
    }

    private static RemoteMessage ToRemote(IMessageSummary summary)
    {
        var envelope = summary.Envelope;
        var from = envelope?.From?.Mailboxes.Select(ToAddress).FirstOrDefault();
        var to = envelope?.To?.Mailboxes.Select(ToAddress).ToList() ?? [];
        var date = envelope?.Date ?? summary.InternalDate ?? DateTimeOffset.UnixEpoch;
        return new RemoteMessage(
            summary.UniqueId.Id,
            MessageText.StripInvisibleControls(envelope?.Subject ?? string.Empty).Trim(),
            from,
            to,
            date,
            MessageText.ToPreview(MessageText.StripInvisibleControls(summary.PreviewText)),
            ToFlags(summary.Flags),
            MessageAttachments.Of(summary.Body).Count > 0,
            (long)(summary.Size ?? 0),
            envelope?.MessageId)
        {
            InReplyTo = envelope?.InReplyTo,
            References = summary.References is { } references ? [.. references] : [],
            Kind = KindOf(summary.Headers, from?.Address),
            ListId = ListIdOf(summary.Headers),
        };
    }

    /// <summary>The kind of mail from the headers fetched with the envelope (Unknown when they were not fetched).</summary>
    internal static MailKind KindOf(HeaderList? headers, string? fromAddress) => headers is null
        ? MailKind.Unknown
        : MailKinds.Classify(fromAddress, new MailKindHeaders(headers[HeaderId.ListId], headers[HeaderId.ListPost], headers[HeaderId.ListUnsubscribe], headers[HeaderId.AutoSubmitted], headers[HeaderId.Precedence]));

    /// <summary>The List-Id header as received, when it names a list.</summary>
    internal static string? ListIdOf(HeaderList? headers) =>
        headers?[HeaderId.ListId] is { } listId && MailingList.Parse(listId) is not null ? listId.Trim() : null;

    private static DomainAddress ToAddress(MimeKit.MailboxAddress mailbox) =>
        new(string.IsNullOrWhiteSpace(mailbox.Name) ? null : MessageText.StripInvisibleControls(mailbox.Name).Trim(), mailbox.Address ?? string.Empty);

    private static string Truncate(string text) => text.Length > MaxTextChars ? text[..MaxTextChars] : text;

    private static async Task<string> DownloadTextAsync(IMailFolder folder, UniqueId uid, BodyPartText part, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await CopyDecodedAsync(folder, uid, part, buffer, cancellationToken, MaxTextChars * 4L).ConfigureAwait(false);
        var charset = part.ContentType.Charset;
        System.Text.Encoding encoding;
        try
        {
            encoding = string.IsNullOrWhiteSpace(charset) ? System.Text.Encoding.UTF8 : System.Text.Encoding.GetEncoding(charset.Trim());
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException)
        {
            encoding = System.Text.Encoding.UTF8;
        }

        return encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>
    /// Streams the raw section (BODY.PEEK[n], never marks the message read) through the
    /// Content-Transfer-Encoding decoder. Works with servers that mishandle "n.MIME" fetches.
    /// Returns false when the decoded part is larger than <paramref name="maxBytes"/> (what was copied is cut).
    /// </summary>
    private static async Task<bool> CopyDecodedAsync(IMailFolder folder, UniqueId uid, BodyPartBasic part, Stream destination, CancellationToken cancellationToken, long maxBytes = long.MaxValue)
    {
        var raw = await folder.GetStreamAsync(uid, SectionOf(part), cancellationToken).ConfigureAwait(false);
        await using var rawScope = raw.ConfigureAwait(false);
        using var filtered = new MimeKit.IO.FilteredStream(raw);
        if (MimeKit.Utils.MimeUtils.TryParse(part.ContentTransferEncoding, out ContentEncoding encoding))
        {
            filtered.Add(MimeKit.IO.Filters.DecoderFilter.Create(encoding));
        }

        var chunk = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            long total = 0;
            int read;
            while ((read = await filtered.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    return false;
                }

                await destination.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }

            return true;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    /// <summary>
    /// IMAP section of a body part. A message that is not multipart has an empty part specifier: its
    /// body is section 1 (RFC 3501 §6.4.5); an empty section would fetch the whole message, headers included.
    /// </summary>
    internal static string SectionOf(BodyPartBasic part) => string.IsNullOrEmpty(part.PartSpecifier) ? "1" : part.PartSpecifier;

    private IMailFolder RequireOpen() => _open is { IsOpen: true } folder ? folder : throw new MailServerException(ProbeOutcome.ProtocolError);

    private async Task<T> GuardAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken, TimeSpan? limit = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit ?? _options.OperationTimeout);
        try
        {
            return await operation(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (MailServerException)
        {
            throw;
        }
        catch (Exception ex) when (MailErrorMapper.IsExpected(ex))
        {
            var outcome = MailErrorMapper.Classify(ex, _tls, timeout.IsCancellationRequested);
            throw new MailServerException(outcome, ex);
        }
    }
}

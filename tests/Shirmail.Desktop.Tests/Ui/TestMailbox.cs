// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Fixed clock so list dates ("10:24", "Yesterday", "23 Oct") are reproducible in screenshots; tests move it on.</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    private long _ticks = now.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

/// <summary>
/// Scripted IMAP server whose content mirrors the reference mock-up. Test data only: every address
/// uses the reserved example.org domain.
/// </summary>
internal sealed class TestMailServer : IImapSessionFactory
{
    private readonly Dictionary<string, Folder> _folders = new(StringComparer.Ordinal);

    public ProbeOutcome? FailWith { get; set; }

    /// <summary>Thrown when the content of a message is asked for: a failure nothing expects.</summary>
    public Exception? ContentFailure { get; set; }

    /// <summary>When set, reading message digests (the clean-up analysis) waits until it completes.</summary>
    public TaskCompletionSource? DigestGate { get; set; }

    /// <summary>When true, the server refuses changes (flags, moves, deletions) with an IMAP NO.</summary>
    public bool RefuseWrites { get; set; }

    /// <summary>Time the server takes to open a folder for writing (a slow server).</summary>
    public TimeSpan WriteDelay { get; set; }

    public List<(string Path, byte[] Mime)> Appended { get; } = [];

    /// <summary>The bytes of an attachment, by part; any other part downloads as a short text naming it.</summary>
    public Dictionary<string, byte[]> PartContents { get; } = [];

    /// <summary>Attachments asked for, by part number.</summary>
    public List<string> PartRequests { get; } = [];

    /// <summary>The server takes its time to send an attachment: until this ends, when set.</summary>
    public Task? PartDelay { get; set; }

    /// <summary>When set, each envelope request waits for one release (a slow first download, page by page).</summary>
    public SemaphoreSlim? FetchGate { get; set; }

    /// <summary>Envelope requests in these folders wait until their task completes (a slow folder).</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> HeldFolders { get; } = new(StringComparer.Ordinal);

    public Folder this[string path] => _folders[path];

    /// <summary>An HTML newsletter as the sanitizer leaves it (inline styles, a link, remote images already removed).</summary>
    public const string NewsletterHtml = """
        <div style="max-width: 600px; font-family: Arial, sans-serif; color: #202124">
          <div style="background-color: #1D70F1; color: #FFFFFF; padding: 20px 24px">
            <h1 style="margin: 0; font-size: 22px">Tech Weekly</h1>
            <p style="margin: 4px 0 0 0">Les nouveautés de la semaine</p>
          </div>
          <div style="padding: 16px 24px">
            <h2 style="font-size: 18px">Découvrez les dernières actualités du secteur</h2>
            <p>Cette semaine : <b>Avalonia 12</b>, les nouveautés de <i>.NET 10</i> et un dossier sur la confidentialité des e-mails.</p>
            <table style="width: 100%; border-collapse: collapse">
              <tr>
                <td style="padding: 8px; border: 1px solid #DADCE0"><b>Dossier</b><br>Pourquoi les pixels espions posent problème</td>
                <td style="padding: 8px; border: 1px solid #DADCE0"><b>Outil</b><br>Un client e-mail qui ne charge rien sans votre accord</td>
              </tr>
            </table>
            <p><a href="https://tech.example.org/semaine">Lire la suite sur le site</a></p>
            <blockquote>« La meilleure donnée est celle qu'on ne collecte pas. »</blockquote>
            <p><img data-shirmail-remote="https://cdn.tech.example.org/dossier.png" alt="Illustration du dossier" width="240" height="120"> <img data-shirmail-remote="https://cdn.tech.example.org/outil.png" alt="Capture de l'outil" width="240" height="120"></p>
          </div>
          <p style="padding: 0 24px; color: #5F6368; font-size: 12px">Vous recevez ce message car vous êtes abonné à Tech Weekly.<img data-shirmail-remote="https://tech.example.org/track/open.gif?id=8841" width="1" height="1" alt=""></p>
        </div>
        """;

    public static TestMailServer LikeReference(DateTimeOffset now)
    {
        var server = new TestMailServer();
        var inbox = server.Add("INBOX", SpecialFolder.Inbox);
        server.Add("Starred", SpecialFolder.Flagged);
        server.Add("Sent", SpecialFolder.Sent);
        var drafts = server.Add("Drafts", SpecialFolder.Drafts);
        server.Add("Spam", SpecialFolder.Junk);
        server.Add("Trash", SpecialFolder.Trash);
        foreach (var name in new[] { "Clients", "Projets", "Factures", "Personnel", "A classer" })
        {
            server.Add(name, SpecialFolder.None);
        }

        var today = new DateTimeOffset(now.ToLocalTime().Date, now.ToLocalTime().Offset);
        inbox.Add("Atelier Nord", "contact@atelier-nord.example.org", "Accès à l'espace de tests", "Bonjour, voici les informations concernant l'accès aux tests.", today.AddDays(-3).AddHours(14), attachment: true);
        inbox.Add("Jean Lefèvre", "jean.lefevre@example.org", "Re: Facture octobre", "Merci pour l'envoi, c'est bien reçu.", today.AddDays(-2).AddHours(16));
        inbox.Add("Pharmacie du Centre", "contact@pharmacie.example.org", "Support - Mise à jour", "Bonjour, nous rencontrons un souci avec la mise à jour.", today.AddDays(-2).AddHours(9));
        inbox.Add("Newsletter Tech", "news@tech.example.org", "Les nouveautés de la semaine", "Découvrez les dernières actualités du secteur.", today.AddDays(-1).AddHours(18), html: NewsletterHtml, blockedImages: 3);
        inbox.Add("Anne Dupont", "anne.dupont@example.org", "Re: Contrat signé", "Parfait, je vous confirme que tout est en ordre.", today.AddDays(-1).AddHours(11), attachment: true);
        inbox.Add("Studio Horizon", "hello@studio-horizon.example.org", "Proposition de partenariat", "Voici les éléments pour notre collaboration.", today.AddHours(8).AddMinutes(56), flagged: true);
        inbox.Add("Contact Pro", "contact@pro.example.org", "Demande d'informations", "Bonjour, je souhaiterais avoir plus d'informations sur vos services.", today.AddHours(9).AddMinutes(17));
        inbox.Add(
            "Sophie Martin",
            "sophie.martin@example.org",
            "Devis site internet",
            "Bonjour Hélène,\n\nSuite à notre échange téléphonique, je vous envoie ma demande de devis pour la refonte de notre site internet.\n\nNous souhaiterions un site vitrine avec présentation de nos services, ainsi qu'un formulaire de contact.\n\nPouvez-vous me faire parvenir une proposition avec un planning estimatif ?\n\nJe reste à votre disposition pour toute question.\n\nBien cordialement,\nSophie Martin\nDirectrice\nSalon de coiffure Belle & Style",
            today.AddHours(10).AddMinutes(24),
            attachment: true,
            attachments: [new AttachmentInfo("Cahier_des_charges.pdf", "application/pdf", 245 * 1024, "2"), new AttachmentInfo("Exemple_site.jpg", "image/jpeg", 1258291, "3")]);
        for (var i = 0; i < 4; i++)
        {
            inbox.Add("Archive bot", "bot@example.org", $"Older message {i}", "Older content.", today.AddDays(-10 - i));
        }

        for (var i = 0; i < 3; i++)
        {
            drafts.Add("Ada", "ada@example.org", $"Draft {i}", "Draft body.", today.AddDays(-i), seen: true);
        }

        return server;
    }

    public Folder Add(string path, SpecialFolder role) => _folders[path] = new Folder(path, role);

    /// <summary>Senders that are mailing lists, with their List-Unsubscribe header (one click).</summary>
    public Dictionary<string, string> Lists { get; } = [];

    public MailQuota? Quota { get; set; }

    /// <summary>Header sections by subject; a message not listed has a minimal one (From, Subject).</summary>
    public Dictionary<string, IReadOnlyList<HeaderField>> HeaderSections { get; } = [];

    private int _serverCallsOnUiThread;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, uint Uid), int> _contentFetches = new();

    /// <summary>How many times each message of a folder had its content downloaded.</summary>
    public IReadOnlyList<int> ContentFetches(string path) => [.. _contentFetches.Where(f => f.Key.Path == path).Select(f => f.Value)];

    /// <summary>Envelope and message downloads that ran on the UI thread (there should be none).</summary>
    public int ServerCallsOnUiThread => Volatile.Read(ref _serverCallsOnUiThread);

    private TaskCompletionSource _inboxChange = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The server has IMAP IDLE (most do).</summary>
    public bool SupportsIdle { get; set; } = true;

    /// <summary>Connections currently waiting in IDLE.</summary>
    public int Watching => Volatile.Read(ref _watching);

    private int _watching;

    /// <summary>What an IDLE server does when a message arrives: wakes every connection waiting on INBOX.</summary>
    public void AnnounceInboxChange() => Interlocked.Exchange(ref _inboxChange, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    /// <summary>Other mailboxes by account address: empty by default, every account then reads this one.</summary>
    public Dictionary<string, TestMailServer> ByAccount { get; } = new(StringComparer.OrdinalIgnoreCase);

    private int _connections;

    /// <summary>Connections asked for since the start, refused ones included.</summary>
    public int Connections => Volatile.Read(ref _connections);

    public Task<IImapSession> OpenAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
    {
        if (ByAccount.TryGetValue(account.EmailAddress, out var other))
        {
            return other.OpenAsync(account, credentials, cancellationToken);
        }

        Interlocked.Increment(ref _connections);
        return FailWith is { } outcome ? throw new MailServerException(outcome) : Task.FromResult<IImapSession>(new Session(this));
    }

    internal sealed class Folder(string path, SpecialFolder role)
    {
        public string Path { get; set; } = path;

        public SpecialFolder Role { get; } = role;

        public SortedDictionary<uint, (RemoteMessage Message, RemoteContent Content)> Messages { get; } = [];

        /// <summary>The "to" of every message added to this folder.</summary>
        public MailboxAddress Recipient { get; set; } = new("Hélène", "helene@example.org");

        public void Add(string name, string address, string subject, string body, DateTimeOffset date, bool attachment = false, bool flagged = false, bool seen = false, IReadOnlyList<AttachmentInfo>? attachments = null, string? html = null, int blockedImages = 0, string? messageId = null, string? inReplyTo = null, string? calendar = null, MailKind? kind = null, string? listId = null, long? size = null, byte[]? protectedMime = null, MessageProtection protection = MessageProtection.None)
        {
            var uid = Messages.Keys.DefaultIfEmpty(0u).Max() + 1;
            var marks = (seen ? MessageMarks.Seen : MessageMarks.None) | (flagged ? MessageMarks.Flagged : MessageMarks.None);
            Messages[uid] = (
                new RemoteMessage(uid, subject, new MailboxAddress(name, address), [Recipient], date, MessageText.ToPreview(body), marks, attachment, size ?? body.Length, messageId)
                {
                    InReplyTo = inReplyTo,
                    References = inReplyTo is null ? [] : [inReplyTo],

                    // As a real server read with its headers: a kind for every message.
                    Kind = kind ?? MailKinds.Classify(address, new MailKindHeaders(listId, null, null, null, null)),
                    ListId = listId,
                },
                // An S/MIME message comes as its raw bytes, as the real session hands it over: the text is read from them.
                protectedMime is not null
                    ? new RemoteContent(string.Empty, false, [], [], null, 0) { Protection = protection, ProtectedMime = protectedMime }
                    : new RemoteContent(body, html is not null, [], attachments ?? [], html, blockedImages) { Calendar = calendar });
        }
    }

    private sealed class Session(TestMailServer server) : IImapSession
    {
        private Folder? _open;

        // A connection kept from earlier fails like a new one once the server is unreachable.
        private void ThrowIfDown()
        {
            if (server.FailWith is { } outcome)
            {
                throw new MailServerException(outcome);
            }
        }

        public Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(CancellationToken cancellationToken)
        {
            ThrowIfDown();
            return Task.FromResult<IReadOnlyList<RemoteFolder>>([.. server._folders.Values.Select(f => new RemoteFolder(f.Path, f.Path, '/', f.Role, true))]);
        }

        public Task<IReadOnlyDictionary<string, FolderCounts>> GetCountsAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, FolderCounts>>(paths.Where(server._folders.ContainsKey).ToDictionary(
                p => p,
                p => new FolderCounts(server._folders[p].Messages.Count, server._folders[p].Messages.Values.Count(m => !m.Message.Flags.HasFlag(MessageMarks.Seen)))));

        public Task<FolderStatus> OpenFolderAsync(string path, CancellationToken cancellationToken)
        {
            ThrowIfDown();
            _open = server._folders[path];
            var unread = _open.Messages.Values.Count(m => !m.Message.Flags.HasFlag(MessageMarks.Seen));
            return Task.FromResult(new FolderStatus(1, (uint)_open.Messages.Count + 1, _open.Messages.Count, unread, 0));
        }

        /// <summary>As a server would: every term required, an excluded one absent, wildcards as the parts between them.</summary>
        private static bool SearchTermsMatch(string text, IReadOnlyList<SearchTerm> terms) =>
            terms.All(t => t.Fragments.All(f => text.Contains(f, StringComparison.OrdinalIgnoreCase)) != t.Negated);

        public Task<IReadOnlyList<uint>> SearchTextAsync(IReadOnlyList<SearchTerm> terms, bool unreadOnly, bool flaggedOnly, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<uint>>([.. _open!.Messages
                .Where(m => SearchTermsMatch(m.Value.Message.Subject + " " + m.Value.Content.PlainText + " " + m.Value.Message.From?.Address, terms))
                .Where(m => !unreadOnly || !m.Value.Message.Flags.HasFlag(MessageMarks.Seen))
                .Where(m => !flaggedOnly || m.Value.Message.Flags.HasFlag(MessageMarks.Flagged))
                .Select(m => m.Key)]);
        public Task<IReadOnlyList<uint>> SearchAsync(MailSearch criteria, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<uint>>([.. _open!.Messages
                .Where(m => SearchTermsMatch(m.Value.Message.Subject + " " + m.Value.Content.PlainText + " " + m.Value.Message.From?.Address, criteria.Terms))
                .Where(m => criteria.From is null || (m.Value.Message.From?.Address ?? string.Empty).Contains(criteria.From, StringComparison.OrdinalIgnoreCase))
                .Where(m => criteria.Subject is null || m.Value.Message.Subject.Contains(criteria.Subject, StringComparison.OrdinalIgnoreCase))
                .Where(m => criteria.To is null || m.Value.Message.To.Any(a => a.Address.Contains(criteria.To, StringComparison.OrdinalIgnoreCase)))
                .Where(m => criteria.Before is not { } before || m.Value.Message.Date.UtcDateTime.Date < before.UtcDateTime.Date)
                .Where(m => criteria.LargerThan is not { } larger || m.Value.Message.Size > larger)
                .Where(m => !criteria.UnreadOnly || !m.Value.Message.Flags.HasFlag(MessageMarks.Seen))
                .Where(m => !criteria.ReadOnly || m.Value.Message.Flags.HasFlag(MessageMarks.Seen))
                .Where(m => criteria.FlaggedOnly ? m.Value.Message.Flags.HasFlag(MessageMarks.Flagged) : !criteria.ExcludeFlagged || !m.Value.Message.Flags.HasFlag(MessageMarks.Flagged))
                .Select(m => m.Key)]);

        public async Task<IReadOnlyList<MessageDigest>> FetchDigestsAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
        {
            if (server.DigestGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return [.. uids.Where(_open!.Messages.ContainsKey).Select(u => _open.Messages[u].Message).Select(m =>
                new MessageDigest(m.Uid, m.From, m.Date, m.Size, m.Flags, m.Subject)
                {
                    ListUnsubscribe = server.Lists.TryGetValue(m.From?.Address ?? string.Empty, out var header) ? header : null,
                    OneClickUnsubscribe = server.Lists.ContainsKey(m.From?.Address ?? string.Empty),
                })];
        }

        public Task<MailQuota?> GetQuotaAsync(CancellationToken cancellationToken) => Task.FromResult(server.Quota);
        public Task<IReadOnlyList<uint>> SearchUidsAsync(uint fromUid, uint toUid, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<uint>>([.. _open!.Messages.Keys.Where(u => u >= fromUid && u <= toUid)]);

        public Task<IReadOnlyDictionary<uint, MessageMarks>> FetchFlagsAsync(uint fromUid, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<uint, MessageMarks>>(_open!.Messages.Where(m => m.Key >= fromUid).ToDictionary(m => m.Key, m => m.Value.Message.Flags));

        public async Task<IReadOnlyList<RemoteMessage>> FetchMessagesAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                Interlocked.Increment(ref server._serverCallsOnUiThread);
            }

            if (server.FetchGate is { } gate)
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            if (server.HeldFolders.TryGetValue(_open!.Path, out var held))
            {
                await held.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return [.. uids.Select(u => _open!.Messages[u].Message)];
        }

        public Task<IReadOnlyList<AttachmentInfo>> FetchAttachmentsAsync(uint uid, CancellationToken cancellationToken) =>
            Task.FromResult(_open!.Messages.TryGetValue(uid, out var m) ? m.Content.Attachments : (IReadOnlyList<AttachmentInfo>)[]);

        /// <summary>Like the real server: a small message comes in one request, its attachments without part numbers.</summary>
        public async Task<RemoteContent?> FetchContentAsync(uint uid, long knownSize, CancellationToken cancellationToken)
        {
            var content = await FetchContentAsync(uid, cancellationToken);
            return knownSize is > 0 and <= 512 * 1024 && content is not null
                ? content with { Attachments = [.. content.Attachments.Select(a => a with { PartSpecifier = null })] }
                : content;
        }

        private Task<RemoteContent?> FetchContentAsync(uint uid, CancellationToken cancellationToken)
        {
            server._contentFetches.AddOrUpdate((_open!.Path, uid), 1, (_, n) => n + 1);
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                Interlocked.Increment(ref server._serverCallsOnUiThread);
            }

            if (server.ContentFailure is { } failure)
            {
                return Task.FromException<RemoteContent?>(failure);
            }

            // A sender declared as a mailing list sends its List-Unsubscribe header with every message.
            return Task.FromResult<RemoteContent?>(_open!.Messages.TryGetValue(uid, out var m)
                ? m.Content with { ListUnsubscribe = server.Lists.GetValueOrDefault(m.Message.From?.Address ?? string.Empty), OneClickUnsubscribe = server.Lists.ContainsKey(m.Message.From?.Address ?? string.Empty) }
                : null);
        }

        public Task<IReadOnlyList<HeaderField>?> FetchHeadersAsync(uint uid, CancellationToken cancellationToken)
        {
            ThrowIfDown();
            if (!_open!.Messages.TryGetValue(uid, out var m))
            {
                return Task.FromResult<IReadOnlyList<HeaderField>?>(null);
            }

            var from = $"{m.Message.From?.Name} <{m.Message.From?.Address}>";
            return Task.FromResult<IReadOnlyList<HeaderField>?>(server.HeaderSections.TryGetValue(m.Message.Subject, out var headers)
                ? headers
                : [new HeaderField("From", from, "From: " + from), new HeaderField("Subject", m.Message.Subject, "Subject: " + m.Message.Subject)]);
        }

        public Task<bool> IsAliveAsync(CancellationToken cancellationToken) => Task.FromResult(server.FailWith is null);

        public async Task<uint> SelectForReadingAsync(string path, CancellationToken cancellationToken) =>
            (await OpenFolderAsync(path, cancellationToken)).UidValidity;

        public async Task<InboxWait> WaitForInboxChangeAsync(InboxWatch watch, CancellationToken cancellationToken)
        {
            ThrowIfDown();
            if (!server.SupportsIdle)
            {
                return new InboxWait(InboxChange.Unsupported);
            }

            var announced = server._inboxChange.Task;
            var found = new InboxMark(1, (uint)server["INBOX"].Messages.Count + 1);
            if (watch.Known is { } known && (known.UidValidity != found.UidValidity || found.UidNext > known.UidNext))
            {
                return new InboxWait(InboxChange.Changed, found);
            }

            using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, watch.Renew);
            watch.Waiting?.Invoke();
            Interlocked.Increment(ref server._watching);
            try
            {
                await announced.WaitAsync(ended.Token);
                watch.Woken?.Invoke();
                return new InboxWait(InboxChange.Changed, found);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                watch.Woken?.Invoke();
                ThrowIfDown();
                return new InboxWait(InboxChange.None, found);
            }
            finally
            {
                Interlocked.Decrement(ref server._watching);
            }
        }

        public async Task<FolderStatus> OpenFolderForWriteAsync(string path, CancellationToken cancellationToken)
        {
            if (server.FailWith is { } outcome)
            {
                throw new MailServerException(outcome);
            }

            if (server.WriteDelay > TimeSpan.Zero)
            {
                await Task.Delay(server.WriteDelay, cancellationToken);
            }

            return await OpenFolderAsync(path, cancellationToken);
        }

        public Task StoreFlagsAsync(IReadOnlyList<uint> uids, MessageMarks add, MessageMarks remove, CancellationToken cancellationToken)
        {
            if (server.RefuseWrites)
            {
                throw new MailServerException(ProbeOutcome.ProtocolError);
            }

            foreach (var uid in uids.Where(_open!.Messages.ContainsKey))
            {
                var (message, content) = _open.Messages[uid];
                _open.Messages[uid] = (message with { Flags = (message.Flags | add) & ~remove }, content);
            }

            return Task.CompletedTask;
        }

        public Task MoveAsync(IReadOnlyList<uint> uids, string targetPath, CancellationToken cancellationToken)
        {
            if (server.RefuseWrites)
            {
                throw new MailServerException(ProbeOutcome.ProtocolError);
            }

            var target = server._folders[targetPath];
            foreach (var uid in uids.Where(_open!.Messages.ContainsKey))
            {
                var (message, content) = _open.Messages[uid];
                _open.Messages.Remove(uid);
                var newUid = (target.Messages.Keys.DefaultIfEmpty(0u).Max()) + 1;
                target.Messages[newUid] = (message with { Uid = newUid }, content);
            }

            return Task.CompletedTask;
        }

        public Task DeletePermanentlyAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
        {
            if (server.RefuseWrites)
            {
                throw new MailServerException(ProbeOutcome.ProtocolError);
            }

            foreach (var uid in uids)
            {
                _open!.Messages.Remove(uid);
            }

            return Task.CompletedTask;
        }

        public Task<string> CreateFolderAsync(string? parentPath, string name, CancellationToken cancellationToken)
        {
            var path = parentPath is null ? name : $"{parentPath}/{name}";
            if (server.RefuseWrites || server._folders.ContainsKey(path))
            {
                throw new MailServerException(ProbeOutcome.ProtocolError);
            }

            server.Add(path, SpecialFolder.None);
            return Task.FromResult(path);
        }

        public Task<string> RenameFolderAsync(string path, string? newParentPath, string newName, CancellationToken cancellationToken)
        {
            var target = newParentPath is null ? newName : $"{newParentPath}/{newName}";
            if (server.RefuseWrites || server._folders.ContainsKey(target))
            {
                throw new MailServerException(ProbeOutcome.ProtocolError);
            }

            foreach (var old in server._folders.Keys.Where(k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal)).ToList())
            {
                var folder = server._folders[old];
                server._folders.Remove(old);
                folder.Path = target + old[path.Length..];
                server._folders[folder.Path] = folder;
            }

            return Task.FromResult(target);
        }

        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken)
        {
            // A real server destroys what is left: Shirmail must have emptied the folder first.
            if (server.RefuseWrites || server._folders[path].Messages.Count > 0)
            {
                throw new MailServerException(ProbeOutcome.ProtocolError);
            }

            server._folders.Remove(path);
            return Task.CompletedTask;
        }
        public Task AppendAsync(string path, byte[] mime, MessageMarks flags, CancellationToken cancellationToken)
        {
            server.Appended.Add((path, mime));
            return Task.CompletedTask;
        }

        public async Task<bool> CopyPartAsync(uint uid, string partSpecifier, Stream destination, CancellationToken cancellationToken)
        {
            server.PartRequests.Add(partSpecifier);
            if (server.PartDelay is { } delay)
            {
                await delay.WaitAsync(cancellationToken);
            }

            var content = server.PartContents.TryGetValue(partSpecifier, out var bytes) ? bytes : System.Text.Encoding.UTF8.GetBytes($"content of part {partSpecifier}");
            await destination.WriteAsync(content, cancellationToken);
            return true;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class TestVault : ISecretVault
{
    private readonly Dictionary<SecretKey, string> _items = [];

    public bool Unavailable { get; set; }

    public Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken)
    {
        if (Unavailable)
        {
            throw new SecretVaultUnavailableException("locked");
        }

        _items[key] = secret;
        return Task.CompletedTask;
    }

    public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken) => Task.FromResult(_items.GetValueOrDefault(key));

    public Task DeleteAsync(SecretKey key, CancellationToken cancellationToken)
    {
        _items.Remove(key);
        return Task.CompletedTask;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>A fresh SQLite file per test, deleted afterwards.</summary>
internal sealed class TempDatabase : IAsyncDisposable
{
    private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shirmail-db-" + Guid.NewGuid().ToString("N"));

    public TempDatabase()
    {
        Path = System.IO.Path.Combine(_directory, "shirmail.db");
        Database = new SqliteDatabase(Path, NullLogger<SqliteDatabase>.Instance);
        Accounts = new SqliteAccountRepository(Database);
        Mail = new SqliteMailStore(Database);
        Operations = new SqlitePendingOperationStore(Database);
    }

    public SqlitePendingOperationStore Operations { get; }

    public string Path { get; }

    public SqliteDatabase Database { get; }

    public SqliteAccountRepository Accounts { get; }

    public SqliteMailStore Mail { get; }

    public static Account NewAccount() => Account.Create(
        new ManualAccountSettings(
            "Ada",
            "ada@example.org",
            "ada",
            new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
            new ServerEndpoint("smtp.example.org", 587, TransportSecurity.StartTls)),
        DateTimeOffset.UtcNow);

    public ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// In-memory IMAP mailbox driving the real synchronization use case: messages can be added,
/// flagged, expunged and the UIDVALIDITY changed between passes.
/// </summary>
internal sealed class FakeMailbox : IImapSessionFactory
{
    private readonly Dictionary<string, FolderData> _folders = new(StringComparer.Ordinal);

    public FakeMailbox()
    {
        AddFolder("INBOX", SpecialFolder.Inbox);
        AddFolder("Sent", SpecialFolder.Sent);
        AddFolder("Clients", SpecialFolder.None);
    }

    private int _sessionsOpened;
    private int _downloading;
    private int _maxDownloading;

    public int SessionsOpened => Volatile.Read(ref _sessionsOpened);

    /// <summary>Downloading the content of this UID fails with an unexpected error.</summary>
    public uint? BrokenContentUid { get; set; }

    /// <summary>Time each message download takes (zero: answered at once).</summary>
    public TimeSpan BodyDelay { get; set; }

    /// <summary>Most message downloads seen running at the same time.</summary>
    public int MaxConcurrentDownloads => Volatile.Read(ref _maxDownloading);

    /// <summary>When true, folders keep modification sequences (CONDSTORE) and answer CHANGEDSINCE.</summary>
    public bool CondStore { get; set; }

    /// <summary>When true, opening a folder for writing fails like a dropped connection.</summary>
    public bool Offline { get; set; }

    /// <summary>When true, the server refuses changes (flags, moves, deletions) with an IMAP NO.</summary>
    public bool RefuseWrites { get; set; }

    /// <summary>Time the server takes to open a folder for writing (a slow server).</summary>
    public TimeSpan WriteDelay { get; set; }

    /// <summary>When set, opening a folder for writing waits until it completes (nothing reaches the server before).</summary>
    public TaskCompletionSource? WriteGate { get; set; }

    /// <summary>What happens on this device once the server has answered (flags or counters), before the answer is used. Runs once.</summary>
    public Func<Task>? WhileAnswering { get; set; }

    private async Task<T> AnswerAsync<T>(T answer)
    {
        if (WhileAnswering is { } meanwhile)
        {
            WhileAnswering = null;
            await meanwhile();
        }

        return answer;
    }

    /// <summary>Commands received, in order (operations may run in parallel: read it once they are done).</summary>
    public List<string> Commands { get; } = [];

    internal void Record(string command)
    {
        lock (Commands)
        {
            Commands.Add(command);
        }
    }

    public FolderData this[string path] => _folders[path];

    public void AddFolder(string path, SpecialFolder role) => _folders[path] = new FolderData(path, role);

    public MailQuota? Quota { get; set; }

    /// <summary>Attachments (with their parts) the server lists for any message.</summary>
    public List<AttachmentInfo> Attachments { get; } = [];

    public void RemoveFolder(string path) => _folders.Remove(path);

    public Task<IImapSession> OpenAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _sessionsOpened);
        return Task.FromResult<IImapSession>(new Session(this));
    }

    internal sealed class FolderData(string path, SpecialFolder role)
    {
        public string Path { get; set; } = path;

        public SpecialFolder Role { get; } = role;

        public uint UidValidity { get; set; } = 1000;

        public uint NextUid { get; set; } = 1;

        public SortedDictionary<uint, (RemoteMessage Message, string Body)> Messages { get; } = [];

        /// <summary>Modification sequence of each message (CONDSTORE); a message missing here never changed.</summary>
        public Dictionary<uint, ulong> ModSeqs { get; } = [];

        public ulong HighestModSeq { get; private set; } = 1;

        private void Touch(uint uid) => ModSeqs[uid] = ++HighestModSeq;

        public uint Add(string subject, DateTimeOffset? date = null, string body = "Body", MessageMarks flags = MessageMarks.None, string from = "sender@example.org")
        {
            var uid = NextUid++;
            Messages[uid] = (new RemoteMessage(uid, subject, new MailboxAddress("Sender", from), [new MailboxAddress(null, "ada@example.org")], date ?? DateTimeOffset.UtcNow.AddMinutes(uid), MessageText.ToPreview(body), flags, false, body.Length, $"<{uid}@test>"), body);
            Touch(uid);
            return uid;
        }

        /// <summary>Changes the flags; as on a real server, the modification sequence only moves when they differ.</summary>
        public void SetFlags(uint uid, MessageMarks flags)
        {
            if (Messages[uid].Message.Flags != flags)
            {
                Messages[uid] = (Messages[uid].Message with { Flags = flags }, Messages[uid].Body);
                Touch(uid);
            }
        }

        public void Reset(uint newValidity)
        {
            UidValidity = newValidity;
            var old = Messages.Values.ToList();
            Messages.Clear();
            NextUid = 1;
            foreach (var (message, body) in old)
            {
                var uid = NextUid++;
                Messages[uid] = (message with { Uid = uid }, body);
            }
        }
    }

    private sealed class Session(FakeMailbox mailbox) : IImapSession
    {
        private FolderData? _open;

        public Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RemoteFolder>>([.. mailbox._folders.Values.Select(f => new RemoteFolder(f.Path, f.Path, '/', f.Role, true))]);

        public Task<IReadOnlyDictionary<string, FolderCounts>> GetCountsAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
            mailbox.AnswerAsync<IReadOnlyDictionary<string, FolderCounts>>(paths.Where(mailbox._folders.ContainsKey).ToDictionary(
                p => p,
                p => new FolderCounts(mailbox._folders[p].Messages.Count, mailbox._folders[p].Messages.Values.Count(m => !m.Message.Flags.HasFlag(MessageMarks.Seen)))));

        public Task<FolderStatus> OpenFolderAsync(string path, CancellationToken cancellationToken)
        {
            mailbox.Record($"SELECT {path}");
            _open = mailbox._folders[path];
            return Task.FromResult(new FolderStatus(_open.UidValidity, _open.NextUid, _open.Messages.Count, _open.Messages.Values.Count(m => !m.Message.Flags.HasFlag(MessageMarks.Seen)), mailbox.CondStore ? _open.HighestModSeq : 0));
        }

        public Task<IReadOnlyList<uint>> SearchUidsAsync(uint fromUid, uint toUid, CancellationToken cancellationToken)
        {
            mailbox.Record($"SEARCH {fromUid}:{toUid}");
            return Task.FromResult<IReadOnlyList<uint>>([.. _open!.Messages.Keys.Where(u => u >= fromUid && u <= toUid)]);
        }

        /// <summary>As a server would: every term required, an excluded one absent, wildcards as the parts between them.</summary>
        private static bool SearchTermsMatch(string text, IReadOnlyList<SearchTerm> terms) =>
            terms.All(t => t.Fragments.All(f => text.Contains(f, StringComparison.OrdinalIgnoreCase)) != t.Negated);

        public Task<IReadOnlyList<uint>> SearchTextAsync(IReadOnlyList<SearchTerm> terms, bool unreadOnly, bool flaggedOnly, CancellationToken cancellationToken)
        {
            mailbox.Record($"SEARCH TEXT {string.Join(' ', terms.Select(t => t.Text))}");
            return Task.FromResult<IReadOnlyList<uint>>([.. _open!.Messages
                .Where(m => SearchTermsMatch(m.Value.Message.Subject + " " + m.Value.Body + " " + m.Value.Message.From?.Address, terms))
                .Where(m => !unreadOnly || !m.Value.Message.Flags.HasFlag(MessageMarks.Seen))
                .Where(m => !flaggedOnly || m.Value.Message.Flags.HasFlag(MessageMarks.Flagged))
                .Select(m => m.Key)]);
        }
        public Task<IReadOnlyList<uint>> SearchAsync(MailSearch criteria, CancellationToken cancellationToken)
        {
            mailbox.Record($"SEARCH from={criteria.From} before={criteria.Before:yyyy-MM-dd} larger={criteria.LargerThan}");
            return Task.FromResult<IReadOnlyList<uint>>([.. _open!.Messages
                .Where(m => SearchTermsMatch(m.Value.Message.Subject + " " + m.Value.Body, criteria.Terms))
                .Where(m => criteria.From is null || (m.Value.Message.From?.Address ?? string.Empty).Contains(criteria.From, StringComparison.OrdinalIgnoreCase))
                .Where(m => criteria.Subject is null || m.Value.Message.Subject.Contains(criteria.Subject, StringComparison.OrdinalIgnoreCase))
                .Where(m => criteria.To is null || m.Value.Message.To.Any(a => a.Address.Contains(criteria.To, StringComparison.OrdinalIgnoreCase)))
                .Where(m => criteria.Before is not { } before || m.Value.Message.Date.UtcDateTime.Date < before.UtcDateTime.Date)
                .Where(m => criteria.LargerThan is not { } larger || m.Value.Message.Size > larger)
                .Where(m => !criteria.UnreadOnly || !m.Value.Message.Flags.HasFlag(MessageMarks.Seen))
                .Where(m => !criteria.ReadOnly || m.Value.Message.Flags.HasFlag(MessageMarks.Seen))
                .Where(m => criteria.FlaggedOnly ? m.Value.Message.Flags.HasFlag(MessageMarks.Flagged) : !criteria.ExcludeFlagged || !m.Value.Message.Flags.HasFlag(MessageMarks.Flagged))
                .Select(m => m.Key)]);
        }

        public Task<IReadOnlyList<MessageDigest>> FetchDigestsAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MessageDigest>>([.. uids.Where(_open!.Messages.ContainsKey).Select(u => _open.Messages[u].Message).Select(m =>
                new MessageDigest(m.Uid, m.From, m.Date, m.Size, m.Flags, m.Subject)
                {
                    ListUnsubscribe = m.From?.Address.StartsWith("news", StringComparison.Ordinal) == true ? $"<https://list.test/u?{m.Uid}>, <mailto:leave@list.test>" : null,
                    OneClickUnsubscribe = m.From?.Address.StartsWith("news", StringComparison.Ordinal) == true,
                })]);

        public Task<MailQuota?> GetQuotaAsync(CancellationToken cancellationToken) => Task.FromResult<MailQuota?>(mailbox.Quota);
        public Task<IReadOnlyDictionary<uint, MessageMarks>> FetchFlagsAsync(uint fromUid, CancellationToken cancellationToken)
        {
            mailbox.Record($"FLAGS {fromUid}:*");
            return mailbox.AnswerAsync<IReadOnlyDictionary<uint, MessageMarks>>(_open!.Messages.Where(m => m.Key >= fromUid).ToDictionary(m => m.Key, m => m.Value.Message.Flags));
        }

        public Task<IReadOnlyDictionary<uint, MessageMarks>> FetchFlagsChangedSinceAsync(uint fromUid, ulong modSeq, CancellationToken cancellationToken)
        {
            if (!mailbox.CondStore)
            {
                return FetchFlagsAsync(fromUid, cancellationToken);
            }

            mailbox.Record($"FLAGS {fromUid}:* CHANGEDSINCE {modSeq}");
            return Task.FromResult<IReadOnlyDictionary<uint, MessageMarks>>(_open!.Messages
                .Where(m => m.Key >= fromUid && _open.ModSeqs.GetValueOrDefault(m.Key) > modSeq)
                .ToDictionary(m => m.Key, m => m.Value.Message.Flags));
        }

        public Task<IReadOnlyList<RemoteMessage>> FetchMessagesAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
        {
            mailbox.Record($"FETCH {uids.Count}");
            return Task.FromResult<IReadOnlyList<RemoteMessage>>([.. uids.Where(_open!.Messages.ContainsKey).Select(u => _open.Messages[u].Message)]);
        }

        public Task<bool> IsAliveAsync(CancellationToken cancellationToken) => Task.FromResult(!mailbox.Offline);

        public async Task<uint> SelectForReadingAsync(string path, CancellationToken cancellationToken) =>
            (await OpenFolderAsync(path, cancellationToken)).UidValidity;

        public Task<InboxWait> WaitForInboxChangeAsync(InboxWatch watch, CancellationToken cancellationToken) =>
            Task.FromResult(new InboxWait(InboxChange.Unsupported));

        public Task<IReadOnlyList<AttachmentInfo>> FetchAttachmentsAsync(uint uid, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AttachmentInfo>>([.. mailbox.Attachments]);

        public async Task<RemoteContent?> FetchContentAsync(uint uid, long knownSize, CancellationToken cancellationToken)
        {
            mailbox.Record($"BODY {uid}");
            if (uid == mailbox.BrokenContentUid)
            {
                throw new InvalidDataException("Unreadable test message.");
            }

            var running = Interlocked.Increment(ref mailbox._downloading);
            InterlockedMax(ref mailbox._maxDownloading, running);
            try
            {
                if (mailbox.BodyDelay > TimeSpan.Zero)
                {
                    await Task.Delay(mailbox.BodyDelay, cancellationToken);
                }

                return _open!.Messages.TryGetValue(uid, out var m) ? new RemoteContent(m.Body, false, [], []) : null;
            }
            finally
            {
                Interlocked.Decrement(ref mailbox._downloading);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            var seen = Volatile.Read(ref target);
            while (value > seen)
            {
                var previous = Interlocked.CompareExchange(ref target, value, seen);
                if (previous == seen)
                {
                    return;
                }

                seen = previous;
            }
        }

        public async Task<FolderStatus> OpenFolderForWriteAsync(string path, CancellationToken cancellationToken)
        {
            if (mailbox.Offline)
            {
                throw new MailServerException(Application.Accounts.ProbeOutcome.Unreachable);
            }

            if (mailbox.WriteGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            if (mailbox.WriteDelay > TimeSpan.Zero)
            {
                await Task.Delay(mailbox.WriteDelay, cancellationToken);
            }

            mailbox.Record($"SELECT-RW {path}");
            return await OpenFolderAsync(path, cancellationToken);
        }

        public Task StoreFlagsAsync(IReadOnlyList<uint> uids, MessageMarks add, MessageMarks remove, CancellationToken cancellationToken)
        {
            if (mailbox.RefuseWrites)
            {
                mailbox.Record("REFUSED");
                throw new MailServerException(Application.Accounts.ProbeOutcome.ProtocolError);
            }

            mailbox.Record($"STORE {string.Join(',', uids)} +{add} -{remove}");
            foreach (var uid in uids.Where(_open!.Messages.ContainsKey))
            {
                _open.SetFlags(uid, (_open.Messages[uid].Message.Flags | add) & ~remove);
            }

            return Task.CompletedTask;
        }

        public Task MoveAsync(IReadOnlyList<uint> uids, string targetPath, CancellationToken cancellationToken)
        {
            if (mailbox.RefuseWrites)
            {
                mailbox.Record("REFUSED");
                throw new MailServerException(Application.Accounts.ProbeOutcome.ProtocolError);
            }

            mailbox.Record($"MOVE {string.Join(',', uids)} {targetPath}");
            var target = mailbox._folders[targetPath];
            foreach (var uid in uids.Where(_open!.Messages.ContainsKey))
            {
                var (message, body) = _open.Messages[uid];
                _open.Messages.Remove(uid);
                var newUid = target.NextUid++;
                target.Messages[newUid] = (message with { Uid = newUid }, body);
            }

            return Task.CompletedTask;
        }

        public Task DeletePermanentlyAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
        {
            if (mailbox.RefuseWrites)
            {
                mailbox.Record("REFUSED");
                throw new MailServerException(Application.Accounts.ProbeOutcome.ProtocolError);
            }

            mailbox.Record($"EXPUNGE {string.Join(',', uids)}");
            foreach (var uid in uids)
            {
                _open!.Messages.Remove(uid);
            }

            return Task.CompletedTask;
        }

        public Task<string> CreateFolderAsync(string? parentPath, string name, CancellationToken cancellationToken)
        {
            var path = parentPath is null ? name : $"{parentPath}/{name}";
            mailbox.Record($"CREATE {path}");
            if (mailbox.RefuseWrites || mailbox._folders.ContainsKey(path))
            {
                throw new MailServerException(Application.Accounts.ProbeOutcome.ProtocolError);
            }

            mailbox.AddFolder(path, SpecialFolder.None);
            return Task.FromResult(path);
        }

        public Task<string> RenameFolderAsync(string path, string? newParentPath, string newName, CancellationToken cancellationToken)
        {
            var target = newParentPath is null ? newName : $"{newParentPath}/{newName}";
            mailbox.Record($"RENAME {path} {target}");
            if (mailbox.RefuseWrites || mailbox._folders.ContainsKey(target))
            {
                throw new MailServerException(Application.Accounts.ProbeOutcome.ProtocolError);
            }

            // Like IMAP RENAME: the subfolders follow, UIDVALIDITY and UIDs are kept.
            foreach (var old in mailbox._folders.Keys.Where(k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal)).ToList())
            {
                var data = mailbox._folders[old];
                mailbox._folders.Remove(old);
                data.Path = target + old[path.Length..];
                mailbox._folders[data.Path] = data;
            }

            return Task.FromResult(target);
        }

        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken)
        {
            mailbox.Record($"DELETE {path}");

            // A real server would destroy the messages left: the test fails if any are.
            if (mailbox.RefuseWrites || mailbox._folders[path].Messages.Count > 0)
            {
                throw new MailServerException(Application.Accounts.ProbeOutcome.ProtocolError);
            }

            mailbox._folders.Remove(path);
            return Task.CompletedTask;
        }
        public Task AppendAsync(string path, byte[] mime, MessageMarks flags, CancellationToken cancellationToken)
        {
            mailbox.Record($"APPEND {path} {mime.Length}");
            var text = System.Text.Encoding.UTF8.GetString(mime);
            var folder = mailbox._folders[path];
            var uid = folder.Add("Appended", body: text, flags: flags);
            var id = System.Text.RegularExpressions.Regex.Match(text, @"(?im)^Message-ID:\s*(<[^>\r\n]+>)");
            if (id.Success)
            {
                folder.Messages[uid] = (folder.Messages[uid].Message with { MessageIdHeader = id.Groups[1].Value }, folder.Messages[uid].Body);
            }

            return Task.CompletedTask;
        }

        public async Task<bool> CopyPartAsync(uint uid, string partSpecifier, Stream destination, CancellationToken cancellationToken)
        {
            mailbox.Record($"PART {uid} {partSpecifier}");
            if (!_open!.Messages.TryGetValue(uid, out var message))
            {
                return false;
            }

            await destination.WriteAsync(System.Text.Encoding.UTF8.GetBytes(message.Body), cancellationToken);
            return true;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class StaticVault(string? password) : ISecretVault
{
    public Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken) => Task.FromResult(password);

    public Task DeleteAsync(SecretKey key, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>SMTP that records what it was given, or answers as scripted.</summary>
internal sealed class ScriptedSmtp : ISmtpSender
{
    public List<(string From, IReadOnlyList<string> Recipients, byte[] Mime)> Sent { get; } = [];

    public SendOutcome Next { get; set; } = new(SendStatus.Sent);

    /// <summary>Called at each message handed to the server, before it is recorded.</summary>
    public Func<Task>? OnSend { get; set; }

    public async Task<SendOutcome> SendAsync(Account account, MailCredentials credentials, string envelopeFrom, IReadOnlyList<string> recipients, byte[] mime, CancellationToken cancellationToken)
    {
        if (OnSend is { } onSend)
        {
            await onSend();
        }

        if (Next.Status == SendStatus.Sent)
        {
            Sent.Add((envelopeFrom, recipients, mime));
        }

        return Next;
    }
}

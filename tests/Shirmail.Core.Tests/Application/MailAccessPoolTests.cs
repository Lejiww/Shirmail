// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

/// <summary>Connections are reused between operations when they still answer; a failed one never is.</summary>
public sealed class MailAccessPoolTests
{
    private static readonly ManualAccountSettings Settings = new(
        "Ada",
        "ada@example.org",
        "ada",
        new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
        new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect));

    private static readonly SyncReport Ok = new(SyncStatus.Success);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task<(MailAccess Access, AccountId Account, Sessions Server, Clock Clock)> CreateAsync(MailPace? pace = null)
    {
        var account = Account.Create(Settings, DateTimeOffset.UtcNow);
        var repository = new MemoryAccounts();
        await repository.AddAsync(account, TestContext.Current.CancellationToken);
        var vault = new MemoryVault();
        await vault.StoreAsync(new SecretKey(account.Id, SecretPurpose.Password), "pw", TestContext.Current.CancellationToken);
        var server = new Sessions();
        var clock = new Clock();
        return (new MailAccess(repository, TestCredentials.For(vault), server, NullLogger<MailAccess>.Instance, clock, pace), account.Id, server, clock);
    }

    private static Task<SyncReport> Succeed(Account account, IImapSession session, CancellationToken cancellationToken) => Task.FromResult(Ok);

    [Fact]
    public async Task A_healthy_connection_is_reused_instead_of_signing_in_again()
    {
        var (access, account, server, clock) = await CreateAsync();

        for (var i = 0; i < 5; i++)
        {
            Assert.True((await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken)).Succeeded);
        }

        // Used again within seconds: trusted as is. Later, it must answer NOOP first.
        Assert.Single(server.Opened);
        Assert.Equal(0, server.Opened[0].Pings);
        clock.Now += MailAccess.TrustedIdleTime + TimeSpan.FromSeconds(1);
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
        Assert.Single(server.Opened);
        Assert.Equal(1, server.Opened[0].Pings);
    }

    [Fact]
    public async Task A_connection_that_stopped_answering_or_got_old_is_replaced()
    {
        var (access, account, server, clock) = await CreateAsync();
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
        server.Opened[0].Alive = false;
        clock.Now += MailAccess.TrustedIdleTime + TimeSpan.FromSeconds(1);

        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
        Assert.Equal(2, server.Opened.Count);
        Assert.True(server.Opened[0].Disposed);

        clock.Now += MailAccess.MaxIdleTime + TimeSpan.FromSeconds(1);
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
        Assert.Equal(3, server.Opened.Count);
        Assert.True(server.Opened[1].Disposed);
    }

    [Fact]
    public async Task A_connection_whose_check_fails_is_closed_and_the_next_one_tried()
    {
        var (access, account, server, clock) = await CreateAsync();
        var gate = new TaskCompletionSource();
        var both = new[]
        {
            access.RunAsync(account, async (_, _, _) => { await gate.Task; return Ok; }, TestContext.Current.CancellationToken),
            access.RunAsync(account, async (_, _, _) => { await gate.Task; return Ok; }, TestContext.Current.CancellationToken),
        };
        await Task.Delay(50, TestContext.Current.CancellationToken);
        gate.SetResult();
        await Task.WhenAll(both);
        Assert.Equal(2, server.Opened.Count);
        foreach (var session in server.Opened)
        {
            session.Broken = true;
        }

        clock.Now += MailAccess.TrustedIdleTime + TimeSpan.FromSeconds(1);
        var report = await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);

        Assert.True(report.Succeeded);
        Assert.Equal(3, server.Opened.Count);
        Assert.True(server.Opened[0].Disposed && server.Opened[1].Disposed);
    }

    [Fact]
    public async Task Connections_kept_since_the_last_check_of_the_mail_are_reused_by_the_next_one()
    {
        var (access, account, server, clock) = await CreateAsync();
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);

        // The next check, at the default interval of the settings: no new sign-in.
        clock.Now += TimeSpan.FromMinutes(Shirmail.Application.Preferences.UserPreferences.DefaultMailCheckMinutes) + TimeSpan.FromSeconds(30);
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);

        Assert.Single(server.Opened);
        Assert.Equal(1, server.Opened[0].Pings);
    }

    [Fact]
    public async Task When_a_kept_connection_no_longer_answers_the_others_are_closed_without_waiting_for_each()
    {
        var (access, account, server, clock) = await CreateAsync();
        var gate = new TaskCompletionSource();
        var three = Enumerable.Range(0, 3)
            .Select(_ => access.RunAsync(account, async (_, _, _) => { await gate.Task; return Ok; }, TestContext.Current.CancellationToken))
            .ToList();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        gate.SetResult();
        await Task.WhenAll(three);
        foreach (var session in server.Opened)
        {
            session.Alive = false;
        }

        clock.Now += TimeSpan.FromMinutes(10);
        Assert.True((await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken)).Succeeded);

        Assert.Equal(4, server.Opened.Count);
        Assert.Equal(1, server.Opened.Take(3).Sum(s => s.Pings));
        Assert.All(server.Opened.Take(3), s => Assert.True(s.Disposed));
    }

    [Fact]
    public async Task No_connection_of_the_former_network_is_used_on_the_new_one()
    {
        var (access, account, server, _) = await CreateAsync();
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);

        // Used a moment ago, so trusted without a question: on another network, it would never answer.
        access.ChangeNetwork();
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);

        Assert.Equal(2, server.Opened.Count);
        Assert.True(server.Opened[0].Disposed);
    }

    [Fact]
    public async Task A_change_of_network_ends_what_is_being_read_and_lets_what_is_written_finish()
    {
        var (access, account, server, _) = await CreateAsync();
        var written = new TaskCompletionSource();
        async Task<SyncReport> ReadAsync(Account of, IImapSession session, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return Ok;
        }

        var reading = access.RunAsync(account, ReadAsync, TestContext.Current.CancellationToken, endsWithNetwork: true);
        var writing = access.RunAsync(account, async (_, _, ct) => { await written.Task.WaitAsync(ct); return Ok; }, TestContext.Current.CancellationToken);
        access.ChangeNetwork();

        Assert.Equal(new SyncReport(SyncStatus.ServerError, ProbeOutcome.Unreachable), await reading.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(writing.IsCompleted);
        written.SetResult();
        Assert.True((await writing).Succeeded);

        // Its connection is not kept for the next one.
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
        Assert.Equal(3, server.Opened.Count);
    }

    [Fact]
    public async Task After_disposal_a_connection_handed_back_is_closed_not_kept()
    {
        var (access, account, server, _) = await CreateAsync();
        var gate = new TaskCompletionSource();
        var running = access.RunAsync(account, async (_, _, _) => { await gate.Task; return Ok; }, TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        await access.DisposeAsync();
        gate.SetResult();
        await running;

        Assert.True(Assert.Single(server.Opened).Disposed);
    }

    [Fact]
    public async Task A_connection_whose_operation_failed_is_closed_not_reused()
    {
        var (access, account, server, _) = await CreateAsync();

        var report = await access.RunAsync(account, (_, _, _) => throw new MailServerException(ProbeOutcome.ProtocolError), TestContext.Current.CancellationToken);
        Assert.Equal(SyncStatus.ServerError, report.Status);
        Assert.True(server.Opened[0].Disposed);

        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
        Assert.Equal(2, server.Opened.Count);
    }

    [Fact]
    public async Task Concurrent_operations_get_their_own_connection_and_at_most_three_are_kept()
    {
        var (access, account, server, _) = await CreateAsync();
        var gate = new TaskCompletionSource();
        var running = Enumerable.Range(0, MailAccess.MaxIdleSessions + 1)
            .Select(_ => access.RunAsync(account, async (_, _, _) => { await gate.Task; return Ok; }, TestContext.Current.CancellationToken))
            .ToList();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        gate.SetResult();
        await Task.WhenAll(running);

        Assert.Equal(MailAccess.MaxIdleSessions + 1, server.Opened.Count);
        Assert.Single(server.Opened, s => s.Disposed);

        await access.ReleaseAsync(account);
        Assert.All(server.Opened, s => Assert.True(s.Disposed));
    }

    /// <summary>Several operations at the same time, each on a connection of its own.</summary>
    private static async Task TogetherAsync(MailAccess access, AccountId account, Sessions server, int count)
    {
        var gate = new TaskCompletionSource();
        var before = server.InUse;
        var running = Enumerable.Range(0, count)
            .Select(_ => access.RunAsync(account, async (_, _, _) => { server.Enter(); await gate.Task; server.Leave(); return Ok; }, TestContext.Current.CancellationToken))
            .ToList();
        await UntilAsync(() => server.InUse == before + count);
        gate.SetResult();
        await Task.WhenAll(running);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.True(i < 1000, "waited for 10 s");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Out_of_sight_one_connection_is_kept_for_the_next_check_and_the_others_are_closed()
    {
        var pace = new MailPace();
        var (access, account, server, _) = await CreateAsync(pace);
        await TogetherAsync(access, account, server, 3);
        Assert.Equal(3, server.Open);

        pace.IsInSight = false;
        await UntilAsync(() => server.Open == 1);

        await TogetherAsync(access, account, server, 3);
        Assert.Equal(1, server.Open);
    }

    [Fact]
    public async Task While_nothing_listens_a_check_shares_one_connection_and_leaves_none_open()
    {
        var pace = new MailPace { IsInSight = false, IsScreenOn = false, IsOnMobileData = true };
        var (access, account, server, _) = await CreateAsync(pace);

        await using (access.BeginWork())
        {
            await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
            await using (access.BeginWork())
            {
                await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
            }

            await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
            Assert.Equal(1, server.Open);
        }

        Assert.Equal(0, server.Open);
        Assert.Single(server.Opened);

        // Alone, an operation closes what it opened.
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
        Assert.Equal(0, server.Open);
    }

    [Fact]
    public async Task The_connections_kept_are_closed_as_soon_as_nothing_listens()
    {
        var pace = new MailPace { IsInSight = false, IsOnMobileData = true };
        var (access, account, server, _) = await CreateAsync(pace);
        await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken);
        Assert.Equal(1, server.Open);

        pace.IsScreenOn = false;

        await UntilAsync(() => server.Open == 0);
    }

    [Fact]
    public async Task Out_of_sight_the_connection_that_listens_is_kept_beside_the_one_of_the_checks()
    {
        var pace = new MailPace { IsInSight = false };
        var (access, account, server, _) = await CreateAsync(pace);
        await access.RunAsync(account, async (_, _, _) => await access.RunAsync(account, Succeed, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken, listens: true);

        Assert.Equal(2, server.Open);
    }

    private sealed class Sessions : IImapSessionFactory
    {
        private int _inUse;

        public List<Session> Opened { get; } = [];

        /// <summary>Connections not closed yet.</summary>
        public int Open
        {
            get
            {
                lock (Opened)
                {
                    return Opened.Count(s => !s.Disposed);
                }
            }
        }

        public int InUse => Volatile.Read(ref _inUse);

        public void Enter() => Interlocked.Increment(ref _inUse);

        public void Leave() => Interlocked.Decrement(ref _inUse);

        public Task<IImapSession> OpenAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
        {
            var session = new Session();
            lock (Opened)
            {
                Opened.Add(session);
            }

            return Task.FromResult<IImapSession>(session);
        }
    }

    private sealed class Session : IImapSession
    {
        public bool Alive { get; set; } = true;

        /// <summary>The check itself fails, as on a broken socket.</summary>
        public bool Broken { get; set; }

        public bool Disposed { get; private set; }

        public int Pings { get; private set; }

        public Task<bool> IsAliveAsync(CancellationToken cancellationToken)
        {
            Pings++;
            return Broken ? throw new IOException("connection reset") : Task.FromResult(Alive);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        public Task<InboxWait> WaitForInboxChangeAsync(InboxWatch watch, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<uint> SelectForReadingAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, FolderCounts>> GetCountsAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<FolderStatus> OpenFolderAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<uint>> SearchUidsAsync(uint fromUid, uint toUid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<uint, MessageMarks>> FetchFlagsAsync(uint fromUid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RemoteMessage>> FetchMessagesAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RemoteContent?> FetchContentAsync(uint uid, long knownSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<AttachmentInfo>> FetchAttachmentsAsync(uint uid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<FolderStatus> OpenFolderForWriteAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task StoreFlagsAsync(IReadOnlyList<uint> uids, MessageMarks add, MessageMarks remove, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task MoveAsync(IReadOnlyList<uint> uids, string targetPath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeletePermanentlyAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task AppendAsync(string path, byte[] mime, MessageMarks flags, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> CopyPartAsync(uint uid, string partSpecifier, Stream destination, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<uint>> SearchTextAsync(IReadOnlyList<SearchTerm> terms, bool unreadOnly, bool flaggedOnly, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<uint>> SearchAsync(MailSearch criteria, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<MessageDigest>> FetchDigestsAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MailQuota?> GetQuotaAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

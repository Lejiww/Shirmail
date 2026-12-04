// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

/// <summary>New mail is announced by the server (IMAP IDLE); failures are retried, missing support ends watching.</summary>
public sealed class WatchInboxTests
{
    private static readonly ManualAccountSettings Settings = new(
        "Ada",
        "ada@example.org",
        "ada",
        new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
        new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect));

    /// <summary>What the server does on each connection, in order.</summary>
    private enum Step
    {
        Change,
        NoIdle,
        Fail,

        /// <summary>A failure nobody expected (not a server error).</summary>
        Crash,
    }

    private static async Task<(WatchInbox Watch, AccountId Account, ScriptedServer Server)> CreateAsync(params Step[] steps)
    {
        var account = Account.Create(Settings, DateTimeOffset.UtcNow);
        var repository = new MemoryAccounts();
        await repository.AddAsync(account, TestContext.Current.CancellationToken);
        var vault = new MemoryVault();
        await vault.StoreAsync(new SecretKey(account.Id, SecretPurpose.Password), "pw", TestContext.Current.CancellationToken);
        var server = new ScriptedServer(steps);
        var access = new MailAccess(repository, TestCredentials.For(vault), server, NullLogger<MailAccess>.Instance);
        return (new WatchInbox(access, new InstantTime(), NullLogger<WatchInbox>.Instance), account.Id, server);
    }

    [Fact]
    public async Task Every_change_synchronizes_and_watching_stops_without_idle_support()
    {
        var (watch, account, server) = await CreateAsync(Step.Change, Step.Change, Step.NoIdle);
        var changes = 0;

        var end = await watch.RunAsync(account, _ => { changes++; return Task.CompletedTask; }, TestContext.Current.CancellationToken);

        Assert.Equal(WatchEnd.Unsupported, end);
        Assert.Equal(2, changes);
        Assert.Equal(1, server.Connections); // the same connection is kept between changes
        Assert.Equal(3, server.RenewIntervals.Count);
        Assert.All(server.RenewIntervals, interval => Assert.True(interval < TimeSpan.FromMinutes(29)));
    }

    [Fact]
    public async Task Network_failures_are_retried_with_growing_delays()
    {
        var (watch, account, server) = await CreateAsync(Step.Fail, Step.Fail, Step.Change, Step.NoIdle);
        var changes = 0;

        var end = await watch.RunAsync(account, _ => { changes++; return Task.CompletedTask; }, TestContext.Current.CancellationToken);

        Assert.Equal(WatchEnd.Unsupported, end);
        Assert.Equal(1, changes);
        Assert.Equal(3, server.Connections); // two refused, then one kept
    }

    [Fact]
    public async Task An_unexpected_failure_or_a_failing_synchronization_does_not_stop_watching()
    {
        var (watch, account, server) = await CreateAsync(Step.Crash, Step.Change, Step.Change, Step.NoIdle);
        var changes = 0;

        var end = await watch.RunAsync(
            account,
            _ => ++changes == 1 ? throw new IOException("storage busy") : Task.CompletedTask,
            TestContext.Current.CancellationToken);

        Assert.Equal(WatchEnd.Unsupported, end);
        Assert.Equal(2, changes);
        Assert.True(server.Connections >= 2);
    }

    [Fact]
    public async Task Missing_credentials_or_account_end_watching()
    {
        var account = Account.Create(Settings, DateTimeOffset.UtcNow);
        var repository = new MemoryAccounts();
        await repository.AddAsync(account, TestContext.Current.CancellationToken);
        var watch = new WatchInbox(
            new MailAccess(repository, TestCredentials.For(new MemoryVault()), new ScriptedServer([]), NullLogger<MailAccess>.Instance),
            new InstantTime(),
            NullLogger<WatchInbox>.Instance);

        Assert.Equal(WatchEnd.NeedsUser, await watch.RunAsync(account.Id, _ => Task.CompletedTask, TestContext.Current.CancellationToken));
        Assert.Equal(WatchEnd.AccountNotFound, await watch.RunAsync(AccountId.New(), _ => Task.CompletedTask, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cancellation_stops_a_waiting_watch()
    {
        var (watch, account, _) = await CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch.RunAsync(account, _ => Task.CompletedTask, cts.Token));
    }

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 120)]
    [InlineData(4, 240)]
    [InlineData(5, 300)]
    [InlineData(40, 300)]
    public void Retry_delays_double_up_to_five_minutes(int failures, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), WatchInbox.RetryDelay(failures));
    }

    /// <summary>Delays complete at once, so retries do not slow the tests.</summary>
    private sealed class InstantTime : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(callback, state, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            return new Wrapped(timer);
        }

        private sealed class Wrapped(Timer timer) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);

            public void Dispose() => timer.Dispose();

            public ValueTask DisposeAsync() => timer.DisposeAsync();
        }
    }

    /// <summary>Each connection plays the next step; past the script, the connection waits until cancelled.</summary>
    private sealed class ScriptedServer(Step[] steps) : IImapSessionFactory
    {
        private int _next;

        public int Connections { get; private set; }

        public List<TimeSpan> RenewIntervals { get; } = [];

        public Task<IImapSession> OpenAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
        {
            Connections++;
            if (_next < steps.Length && steps[_next] == Step.Fail)
            {
                _next++;
                throw new MailServerException(ProbeOutcome.Unreachable);
            }

            if (_next < steps.Length && steps[_next] == Step.Crash)
            {
                _next++;
                throw new InvalidOperationException("unexpected");
            }

            return Task.FromResult<IImapSession>(new Session(this));
        }

        private sealed class Session(ScriptedServer server) : IImapSession
        {
            public async Task<InboxChange> WaitForInboxChangeAsync(TimeSpan renewEvery, CancellationToken cancellationToken)
            {
                server.RenewIntervals.Add(renewEvery);
                if (server._next >= server.Steps.Length)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                return server.Steps[server._next++] == Step.Change ? InboxChange.Changed : InboxChange.Unsupported;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;

            public Task<bool> IsAliveAsync(CancellationToken cancellationToken) => Task.FromResult(true);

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

        private Step[] Steps => steps;
    }
}

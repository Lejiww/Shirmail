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
        return (new WatchInbox(access, new InboxMarks(), AlwaysAwake.Instance, new TestTime(), NullLogger<WatchInbox>.Instance), account.Id, server);
    }

    [Fact]
    public async Task Every_change_synchronizes_and_watching_stops_without_idle_support()
    {
        var (watch, account, server) = await CreateAsync(Step.Change, Step.Change, Step.NoIdle);
        var changes = 0;

        var end = await watch.RunAsync(account, _ => { changes++; return Task.FromResult(true); }, TestContext.Current.CancellationToken);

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

        var end = await watch.RunAsync(account, _ => { changes++; return Task.FromResult(true); }, TestContext.Current.CancellationToken);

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
            _ => ++changes == 1 ? throw new IOException("storage busy") : Task.FromResult(true),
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
            new InboxMarks(),
            AlwaysAwake.Instance,
            new TestTime(),
            NullLogger<WatchInbox>.Instance);

        Assert.Equal(WatchEnd.NeedsUser, await watch.RunAsync(account.Id, _ => Task.FromResult(true), TestContext.Current.CancellationToken));
        Assert.Equal(WatchEnd.AccountNotFound, await watch.RunAsync(AccountId.New(), _ => Task.FromResult(true), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cancellation_stops_a_waiting_watch()
    {
        var (watch, account, _) = await CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch.RunAsync(account, _ => Task.FromResult(true), cts.Token));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(6, 160)]
    [InlineData(7, 300)]
    [InlineData(40, 300)]
    public void Retry_delays_double_up_to_five_minutes(int failures, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), WatchInbox.RetryDelay(failures));
    }

    // ---- Against a server with an inbox of its own ----

    private sealed record Live(WatchInbox Watch, AccountId Account, LiveServer Server, InboxMarks Inboxes, TestAwake Awake, TestTime Time, MailAccess Access, MailPace Pace) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Task? _running;

        public List<InboxMark> Changes { get; } = [];

        /// <summary>What each change does, and whether the inbox could be read (by default it could, and the marks did not move).</summary>
        public Func<Task<bool>> OnChange { get; set; } = () => Task.FromResult(true);

        public void Start() => _running = Watch.RunAsync(
            Account,
            _ =>
            {
                Changes.Add(Server.Inbox);
                return OnChange();
            },
            _stop.Token);

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            if (_running is not null)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _running);
            }

            _stop.Dispose();
        }
    }

    private static async Task<Live> LiveAsync(bool delaysPass = true, MemoryVault? vault = null, FakeOAuth? provider = null)
    {
        var account = provider is null
            ? Account.Create(Settings, DateTimeOffset.UtcNow)
            : Account.CreateOAuth(OAuthProvider.Microsoft, "Ada", "ada@example.org", DateTimeOffset.UtcNow);
        var repository = new MemoryAccounts();
        await repository.AddAsync(account, TestContext.Current.CancellationToken);
        vault ??= new MemoryVault();
        await vault.StoreAsync(new SecretKey(account.Id, provider is null ? SecretPurpose.Password : SecretPurpose.RefreshToken), "pw", TestContext.Current.CancellationToken);
        var server = new LiveServer();
        var inboxes = new InboxMarks();
        inboxes.Set(account.Id, server.Inbox);
        var awake = new TestAwake();
        var time = new TestTime(delaysPass);
        var pace = new MailPace { IsInSight = false, IsOnMobileData = true };
        var credentials = provider is null ? TestCredentials.For(vault) : new AccountCredentials(vault, provider, time, NullLogger<AccountCredentials>.Instance);
        var access = new MailAccess(repository, credentials, server, NullLogger<MailAccess>.Instance, time, pace);
        return new Live(new WatchInbox(access, inboxes, awake, time, NullLogger<WatchInbox>.Instance, pace), account.Id, server, inboxes, awake, time, access, pace);
    }

    [Fact]
    public async Task Mail_that_arrived_while_nobody_waited_is_reported_when_the_wait_begins_and_only_once()
    {
        await using var live = await LiveAsync();
        live.Server.Arrive(announced: false);

        live.Start();
        await live.Server.WaitingAsync();

        Assert.Equal([new InboxMark(1, 6)], live.Changes);
        Assert.Equal(new InboxMark(1, 6), live.Server.Waits[^1].Known);
    }

    [Fact]
    public async Task Mail_that_could_not_be_read_is_reported_again_until_it_is()
    {
        await using var live = await LiveAsync();
        live.OnChange = () => Task.FromResult(live.Changes.Count == 3);
        live.Server.Arrive(announced: false);

        live.Start();
        await live.Server.WaitingAsync();

        Assert.Equal(3, live.Changes.Count);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)], live.Time.Delays);
    }

    [Fact]
    public async Task Mail_that_arrives_while_a_change_is_being_read_is_reported_too()
    {
        await using var live = await LiveAsync();
        var late = false;
        live.OnChange = () =>
        {
            live.Inboxes.Set(live.Account, live.Server.Inbox);
            if (!late)
            {
                late = true;
                live.Server.Arrive(announced: true); // nobody waits at this moment
            }

            return Task.FromResult(true);
        };

        live.Start();
        await live.Server.WaitingAsync();
        live.Server.Arrive(announced: true);
        await live.Server.WaitingAsync();

        Assert.Equal([new InboxMark(1, 6), new InboxMark(1, 7)], live.Changes);
    }

    [Fact]
    public async Task An_inbox_not_read_yet_is_read_when_the_watch_begins()
    {
        await using var live = await LiveAsync();
        live.Inboxes.Set(live.Account, new InboxMark(0, 0));

        live.Start();
        await live.Server.WaitingAsync();

        Assert.Single(live.Changes);
    }

    [Fact]
    public async Task A_connection_lost_after_it_waited_is_made_again_at_once()
    {
        await using var live = await LiveAsync(delaysPass: false);
        live.Start();
        await live.Server.WaitingAsync();

        live.Time.Now += TimeSpan.FromMinutes(5);
        live.Server.Drop(ProbeOutcome.Unreachable);
        await live.Server.WaitingAsync();

        Assert.Equal(2, live.Server.Connections);
        Assert.Empty(live.Time.Delays);
        Assert.Equal(WatchInbox.RenewEvery, live.Server.Waits[^1].RenewEvery);
        Assert.Empty(live.Changes);
    }

    [Fact]
    public async Task A_connection_lost_as_soon_as_it_waits_is_made_again_after_a_delay()
    {
        await using var live = await LiveAsync();
        live.Start();
        await live.Server.WaitingAsync();

        live.Time.Now += TimeSpan.FromSeconds(5);
        live.Server.Drop(ProbeOutcome.Unreachable);
        await live.Server.WaitingAsync();

        Assert.Equal([TimeSpan.FromSeconds(5)], live.Time.Delays);
    }

    [Fact]
    public async Task A_network_that_drops_silent_connections_gets_them_renewed_sooner()
    {
        await using var live = await LiveAsync();
        live.Start();
        for (var i = 0; i < 3; i++)
        {
            await live.Server.WaitingAsync();
            live.Time.Now += TimeSpan.FromMinutes(5);
            live.Server.Drop(ProbeOutcome.Timeout);
        }

        await live.Server.WaitingAsync();
        Assert.Equal([9, 4.5, 3, 3], live.Server.Waits.Select(w => w.RenewEvery.TotalMinutes));

        // What was learnt about a network is forgotten with it.
        live.Watch.Renew(all: true);
        await live.Server.WaitingAsync();
        Assert.Equal(9, live.Server.Waits[^1].RenewEvery.TotalMinutes);
    }

    [Fact]
    public async Task A_message_found_by_a_check_but_never_announced_makes_the_wait_prove_its_connection()
    {
        await using var live = await LiveAsync();
        live.Start();
        await live.Server.WaitingAsync();
        live.Time.Now += TimeSpan.FromMinutes(5);

        // Another account, or an inbox where nothing is new: the wait goes on.
        live.Inboxes.Set(AccountId.New(), new InboxMark(1, 9));
        live.Inboxes.Set(live.Account, live.Server.Inbox);
        Assert.Equal(TimeSpan.FromMinutes(4), live.Watch.UntilNextRenewal());

        live.Server.Arrive(announced: false);
        live.Inboxes.Set(live.Account, live.Server.Inbox);
        await live.Server.WaitingAsync();

        // The check has already read the message: it is not reported again, and a connection that answers is kept.
        Assert.Equal(WatchInbox.RenewEvery, live.Watch.UntilNextRenewal());
        Assert.Empty(live.Changes);
        Assert.Equal(1, live.Server.Connections);
    }

    [Fact]
    public async Task A_kept_connection_that_no_longer_answers_makes_the_wait_prove_its_own()
    {
        await using var live = await LiveAsync();
        live.Start();
        await live.Server.WaitingAsync();
        await CheckAsync();
        live.Time.Now += TimeSpan.FromMinutes(5);
        await CheckAsync();
        Assert.Single(live.Server.Waits);

        live.Time.Now += TimeSpan.FromMinutes(3);
        live.Server.Answers = false;
        await CheckAsync();
        await live.Server.WaitingAsync();

        Assert.Equal(2, live.Server.Waits.Count);
        Assert.Equal(WatchInbox.RenewEvery, live.Watch.UntilNextRenewal());

        Task CheckAsync() => live.Access.RunAsync(live.Account, (_, _, _) => Task.FromResult(new SyncReport(SyncStatus.Success)), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_device_that_slept_renews_what_is_due_and_nothing_else()
    {
        await using var live = await LiveAsync();
        Assert.Null(live.Watch.UntilNextRenewal());
        live.Start();
        await live.Server.WaitingAsync();
        Assert.Equal(WatchInbox.RenewEvery, live.Watch.UntilNextRenewal());

        live.Time.Now += TimeSpan.FromMinutes(5);
        live.Watch.Renew(all: false);
        Assert.Equal(TimeSpan.FromMinutes(4), live.Watch.UntilNextRenewal());
        Assert.Single(live.Server.Waits);

        live.Time.Now += TimeSpan.FromMinutes(10);
        Assert.Equal(TimeSpan.Zero, live.Watch.UntilNextRenewal());
        live.Watch.Renew(all: false);
        await live.Server.WaitingAsync();
        Assert.Equal(WatchInbox.RenewEvery, live.Watch.UntilNextRenewal());
        Assert.Equal(1, live.Server.Connections);
    }

    [Fact]
    public async Task A_wait_ends_before_the_sign_in_of_its_connection_and_goes_on_with_a_new_one()
    {
        var provider = new FakeOAuth();
        await using var live = await LiveAsync(delaysPass: false, provider: provider);
        provider.NextRefresh = new OAuthTokens("access 1", live.Time.Now + TimeSpan.FromMinutes(14), null);
        live.Start();
        await live.Server.WaitingAsync();
        Assert.Equal(WatchInbox.RenewEvery, live.Watch.UntilNextRenewal());

        // Three minutes are left before the token must be renewed: past its expiry, the server would announce nothing.
        live.Time.Now += WatchInbox.RenewEvery;
        live.Watch.Renew(all: false);
        await live.Server.WaitingAsync();
        Assert.Equal(TimeSpan.FromMinutes(3), live.Watch.UntilNextRenewal());
        Assert.Equal(TimeSpan.FromMinutes(3), live.Server.Waits[^1].RenewEvery);
        Assert.Equal(1, live.Server.Connections);

        provider.NextRefresh = new OAuthTokens("access 2", live.Time.Now + TimeSpan.FromHours(1), null);
        live.Time.Now += TimeSpan.FromMinutes(3);
        live.Watch.Renew(all: false);
        await live.Server.WaitingAsync();

        // Replaced at once: no failure, no delay, the former connection closed.
        Assert.Equal(WatchInbox.RenewEvery, live.Watch.UntilNextRenewal());
        Assert.Equal(2, live.Server.Connections);
        Assert.Equal(1, live.Server.Open);
        Assert.Empty(live.Time.Delays);
        Assert.Empty(live.Changes);
    }

    [Fact]
    public async Task A_network_that_comes_back_ends_the_delay_before_the_next_attempt()
    {
        await using var live = await LiveAsync(delaysPass: false);
        live.Server.Refuses = true;
        live.Start();
        await live.Time.DelayedAsync();
        Assert.Equal(TimeSpan.FromSeconds(5), live.Watch.UntilNextRenewal());
        Assert.Equal(0, live.Awake.Held);

        live.Server.Refuses = false;
        live.Watch.Renew(all: true);
        await live.Server.WaitingAsync();

        Assert.Equal(2, live.Server.Connections);
    }

    [Fact]
    public async Task A_change_of_network_replaces_the_connection_that_waits_without_a_delay_nor_a_question_to_it()
    {
        await using var live = await LiveAsync(delaysPass: false);
        live.Start();
        await live.Server.WaitingAsync();

        live.Server.Arrive(announced: false);
        live.Watch.Renew(all: true);
        await live.Server.WaitingAsync();

        Assert.Equal([new InboxMark(1, 6)], live.Changes);
        Assert.True(live.Server.Connections >= 2);
        Assert.Empty(live.Time.Delays);
        Assert.Equal(WatchInbox.RenewEvery, live.Server.Waits[^1].RenewEvery);
    }

    [Fact]
    public async Task Secrets_out_of_reach_for_a_moment_do_not_end_watching()
    {
        var vault = new MemoryVault();
        await using var live = await LiveAsync(delaysPass: false, vault);
        vault.Unavailable = true;
        live.Start();
        await live.Time.DelayedAsync();
        Assert.Equal(0, live.Server.Connections);

        vault.Unavailable = false;
        live.Time.Now += TimeSpan.FromSeconds(30);
        live.Watch.Renew(all: false);
        await live.Server.WaitingAsync();
    }

    [Fact]
    public async Task The_device_sleeps_during_the_waits_only()
    {
        await using var live = await LiveAsync();
        var held = -1;
        live.OnChange = () =>
        {
            held = live.Awake.Held;
            live.Inboxes.Set(live.Account, live.Server.Inbox);
            return Task.FromResult(true);
        };
        live.Start();
        await live.Server.WaitingAsync();
        Assert.Equal(0, live.Awake.Held);

        live.Server.Arrive(announced: true);
        await live.Server.WaitingAsync();

        Assert.Equal(1, held);
        Assert.Equal(0, live.Awake.Held);
        Assert.All(live.Awake.Longest, longest => Assert.Equal(WatchInbox.LongestWork, longest));
    }

    [Fact]
    public async Task With_the_screen_off_on_mobile_data_nothing_waits_and_no_connection_is_open()
    {
        await using var live = await LiveAsync();
        live.Start();
        await live.Server.WaitingAsync();
        Assert.Equal(1, live.Server.Open);

        live.Pace.IsScreenOn = false;

        await UntilAsync(() => live.Server.Open == 0 && live.Awake.Held == 0);
        Assert.Null(live.Watch.UntilNextRenewal());
        Assert.Single(live.Server.Waits);
        Assert.Empty(live.Changes);

        // Neither the clock nor another network makes it listen.
        live.Time.Now += TimeSpan.FromHours(1);
        live.Watch.Renew(all: false);
        live.Watch.Renew(all: true);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Single(live.Server.Waits);
        Assert.Equal(0, live.Server.Open);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Listening_again_reports_at_once_what_arrived_meanwhile_and_only_if_something_did(bool arrived)
    {
        await using var live = await LiveAsync();
        live.Start();
        await live.Server.WaitingAsync();
        live.Pace.IsScreenOn = false;
        await UntilAsync(() => live.Server.Open == 0);
        if (arrived)
        {
            live.Server.Arrive(announced: false);
        }

        live.Pace.IsScreenOn = true;
        await live.Server.WaitingAsync();

        Assert.Equal(arrived ? [new InboxMark(1, 6)] : [], live.Changes);
        Assert.Equal(WatchInbox.RenewEvery, live.Watch.UntilNextRenewal());
    }

    [Fact]
    public async Task A_watch_begun_while_nothing_listens_waits_to_be_allowed()
    {
        await using var live = await LiveAsync();
        live.Pace.IsScreenOn = false;
        live.Start();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(0, live.Server.Connections);
        Assert.Equal(0, live.Awake.Held);

        live.Pace.IsOnMobileData = false;
        await live.Server.WaitingAsync();

        Assert.Equal(1, live.Server.Connections);
    }

    [Fact]
    public async Task Asked_to_rest_during_the_delay_before_another_attempt_nothing_is_attempted()
    {
        await using var live = await LiveAsync(delaysPass: false);
        live.Server.Refuses = true;
        live.Start();
        await live.Time.DelayedAsync();

        live.Pace.IsScreenOn = false;
        await UntilAsync(() => live.Watch.UntilNextRenewal() is null && live.Awake.Held == 0);
        Assert.Equal(1, live.Server.Connections);

        live.Server.Refuses = false;
        live.Pace.IsScreenOn = true;
        await live.Server.WaitingAsync();
        Assert.Equal(2, live.Server.Connections);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.True(i < 1000, "waited for 10 s");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Counts what keeps the device awake.</summary>
    private sealed class TestAwake : IDeviceAwake
    {
        private int _held;

        public int Held => Volatile.Read(ref _held);

        public System.Collections.Concurrent.ConcurrentBag<TimeSpan> Longest { get; } = [];

        public IDisposable Hold(TimeSpan atMost)
        {
            Longest.Add(atMost);
            Interlocked.Increment(ref _held);
            return new Holding(this);
        }

        private sealed class Holding(TestAwake awake) : IDisposable
        {
            private int _ended;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _ended, 1) == 0)
                {
                    Interlocked.Decrement(ref awake._held);
                }
            }
        }
    }

    /// <summary>A clock set by the test; delays end at once (retries do not slow the tests), or never.</summary>
    private sealed class TestTime(bool delaysPass = true) : TimeProvider
    {
        private readonly SemaphoreSlim _delayed = new(0);
        private long _ticks = new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        public DateTimeOffset Now
        {
            get => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _ticks, value.UtcTicks);
        }

        public System.Collections.Concurrent.ConcurrentQueue<TimeSpan> Delays { get; } = [];

        public override DateTimeOffset GetUtcNow() => Now;

        public async Task DelayedAsync() =>
            Assert.True(await _delayed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "no delay began");

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Enqueue(dueTime);
            _delayed.Release();
            return new Wrapped(new Timer(callback, state, delaysPass ? TimeSpan.Zero : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
        }

        private sealed class Wrapped(Timer timer) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => timer.Dispose();

            public ValueTask DisposeAsync() => timer.DisposeAsync();
        }
    }

    /// <summary>A server with an inbox: it compares it when a wait begins, announces what arrives and hangs up when told to.</summary>
    private sealed class LiveServer : IImapSessionFactory
    {
        private readonly SemaphoreSlim _waiting = new(0);
        private TaskCompletionSource<ProbeOutcome?> _event = NewEvent();
        private int _connections;
        private int _open;

        public InboxMark Inbox { get; private set; } = new(1, 5);

        public int Connections => Volatile.Read(ref _connections);

        /// <summary>Connections made and not closed yet.</summary>
        public int Open => Volatile.Read(ref _open);

        /// <summary>No connection gets through.</summary>
        public bool Refuses { get; set; }

        /// <summary>Whether a connection kept for later still answers.</summary>
        public bool Answers { get; set; } = true;

        public List<InboxWatch> Waits { get; } = [];

        /// <summary>Until a connection waits for new mail.</summary>
        public async Task WaitingAsync() =>
            Assert.True(await _waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "nobody waits for new mail");

        /// <summary>A message arrives; <paramref name="announced"/>: the connections that wait are told.</summary>
        public void Arrive(bool announced)
        {
            Inbox = Inbox with { UidNext = Inbox.UidNext + 1 };
            if (announced)
            {
                Next(null);
            }
        }

        /// <summary>The connections that wait are lost.</summary>
        public void Drop(ProbeOutcome outcome) => Next(outcome);

        public Task<IImapSession> OpenAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _connections);
            if (Refuses)
            {
                throw new MailServerException(ProbeOutcome.Unreachable);
            }

            Interlocked.Increment(ref _open);
            return Task.FromResult<IImapSession>(new Session(WaitAsync, () => Answers, () => Interlocked.Decrement(ref _open)));
        }

        private static TaskCompletionSource<ProbeOutcome?> NewEvent() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        private void Next(ProbeOutcome? lost) => Interlocked.Exchange(ref _event, NewEvent()).TrySetResult(lost);

        private async Task<InboxWait> WaitAsync(InboxWatch watch, CancellationToken cancellationToken)
        {
            var next = Volatile.Read(ref _event).Task;
            var found = Inbox;
            if (watch.Known is { } known && (known.UidValidity != found.UidValidity || found.UidNext > known.UidNext))
            {
                return new InboxWait(InboxChange.Changed, found);
            }

            Waits.Add(watch);
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, watch.Renew);
            watch.Waiting?.Invoke();
            _waiting.Release();
            try
            {
                return await next.WaitAsync(ended.Token) is { } lost
                    ? throw new MailServerException(lost)
                    : new InboxWait(InboxChange.Changed, found);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new InboxWait(InboxChange.None, found);
            }
            finally
            {
                watch.Woken?.Invoke();
            }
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

            return Task.FromResult<IImapSession>(new Session(WaitAsync));
        }

        private async Task<InboxWait> WaitAsync(InboxWatch watch, CancellationToken cancellationToken)
        {
            RenewIntervals.Add(watch.RenewEvery);
            if (_next >= steps.Length)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return new InboxWait(steps[_next++] == Step.Change ? InboxChange.Changed : InboxChange.Unsupported);
        }
    }

    /// <summary>A connection that only waits for new mail.</summary>
    private sealed class Session(Func<InboxWatch, CancellationToken, Task<InboxWait>> wait, Func<bool>? answers = null, Action? closed = null) : IImapSession
    {
        public Task<InboxWait> WaitForInboxChangeAsync(InboxWatch watch, CancellationToken cancellationToken) => wait(watch, cancellationToken);

        public ValueTask DisposeAsync()
        {
            closed?.Invoke();
            return ValueTask.CompletedTask;
        }

        public Task<bool> IsAliveAsync(CancellationToken cancellationToken) => Task.FromResult(answers?.Invoke() ?? true);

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

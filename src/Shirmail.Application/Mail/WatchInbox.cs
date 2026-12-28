// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Mail;

/// <summary>Why <see cref="WatchInbox.RunAsync"/> stopped watching.</summary>
public enum WatchEnd
{
    /// <summary>The server does not support IMAP IDLE: periodic synchronization alone applies.</summary>
    Unsupported,

    /// <summary>Credentials are missing or must be renewed: synchronization reports it to the user.</summary>
    NeedsUser,

    /// <summary>The account no longer exists.</summary>
    AccountNotFound,
}

/// <summary>
/// Use case: be told as soon as the INBOX of an account changes (IMAP IDLE, RFC 2177), on a connection
/// of its own. Each change calls <c>onChange</c>, which synchronizes. Periodic synchronization stays in place in any
/// case: watching only makes new mail arrive sooner.
/// <para>
/// Nothing is missed between two waits: the inbox found when a wait begins is compared with what this device has read,
/// and one that has moved on counts as a change. A connection lost after it had been waiting is made again at once;
/// failures that follow each other are retried after 5 s, 10, 20, 40, 80, 160, then 5 minutes at most: a network just back
/// often takes a few seconds to work.
/// </para>
/// <para>
/// A connection can die without a word: the wait goes on, and nothing is ever announced. The periodic synchronization
/// gives it away, by finding its own connection dead or a message the wait did not announce: the wait then has to prove
/// its connection at once, instead of staying deaf until its renewal.
/// </para>
/// <para>
/// A phone sleeps with its timers stopped: it is kept awake from the moment a wait ends until the next one begins, and
/// whoever wakes it up calls <see cref="Renew"/>, at the latest after <see cref="UntilNextRenewal"/>.
/// </para>
/// <para>
/// While <see cref="MailPace.Listens"/> is false, nothing is waited for and no connection is open. Listening again begins
/// by comparing the inbox, as any wait: what arrived meanwhile is reported at once.
/// </para>
/// </summary>
public sealed partial class WatchInbox
{
    /// <summary>IDLE is renewed well before the 29 minutes after which servers may drop it.</summary>
    public static readonly TimeSpan RenewEvery = TimeSpan.FromMinutes(9);

    /// <summary>A network that forgets silent connections sooner: they are renewed more often, down to this.</summary>
    public static readonly TimeSpan ShortestRenewal = TimeSpan.FromMinutes(3);

    /// <summary>A connection that waited this long worked: once lost, it is made again without delay.</summary>
    public static readonly TimeSpan ProvenWait = TimeSpan.FromMinutes(1);

    /// <summary>Longest time a device is kept awake for one change.</summary>
    public static readonly TimeSpan LongestWork = TimeSpan.FromMinutes(2);

    /// <summary>A renewal due this soon is done now, rather than waking the device up again.</summary>
    private static readonly TimeSpan DueSoon = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    /// <summary>An inbox this process has not read yet: whatever the server has counts as a change.</summary>
    private static readonly InboxMark NotRead = new(0, 0);

    private readonly MailAccess _access;
    private readonly InboxMarks _inboxes;
    private readonly IDeviceAwake _awake;
    private readonly TimeProvider _time;
    private readonly MailPace _pace;
    private readonly ILogger<WatchInbox> _logger;
    private readonly ConcurrentDictionary<Watch, byte> _watches = new();

    public WatchInbox(MailAccess access, InboxMarks inboxes, IDeviceAwake awake, TimeProvider time, ILogger<WatchInbox> logger, MailPace? pace = null)
    {
        _access = access;
        _inboxes = inboxes;
        _awake = awake;
        _time = time;
        _logger = logger;
        _pace = pace ?? new MailPace();
        _pace.Changed += (_, _) => RestIfAsked();
        access.ConnectionLost += (_, accountId) => Prove(accountId);
        inboxes.Moved += (_, accountId) => Prove(accountId);
    }

    /// <summary>Nothing is to be listened to any more: every wait ends now.</summary>
    private void RestIfAsked()
    {
        if (_pace.Listens)
        {
            return;
        }

        foreach (var watch in _watches.Keys)
        {
            watch.End();
        }
    }

    /// <summary>The wait of this account, if there is one, is renewed now: a connection that no longer answers is replaced.</summary>
    private void Prove(AccountId accountId)
    {
        foreach (var watch in _watches.Keys)
        {
            if (watch.AccountId == accountId)
            {
                watch.Wake(DateTimeOffset.MaxValue, networkChanged: false);
            }
        }
    }

    /// <summary>
    /// Makes the watches prove their connection now: those whose time has come by the clock (the device slept
    /// meanwhile), or every one of them when the network changed (<paramref name="all"/>). Returns at once; the device
    /// stays awake until they wait again.
    /// </summary>
    public void Renew(bool all)
    {
        var limit = _time.GetUtcNow() + DueSoon;
        foreach (var watch in _watches.Keys)
        {
            watch.Wake(limit, all);
        }

        if (all)
        {
            _access.ChangeNetwork();
        }
    }

    /// <summary>Time left before a watch must be renewed (zero: overdue; null: nothing is being waited for).</summary>
    public TimeSpan? UntilNextRenewal()
    {
        DateTimeOffset? next = null;
        foreach (var watch in _watches.Keys)
        {
            if (watch.Due is { } due && (next is null || due < next))
            {
                next = due;
            }
        }

        return next is { } at ? TimeSpan.FromTicks(Math.Max(0, (at - _time.GetUtcNow()).Ticks)) : null;
    }

    /// <summary>
    /// Watches until cancelled (throws <see cref="OperationCanceledException"/>) or until watching cannot work.
    /// <paramref name="onChange"/> reads the inbox and says whether it could: if not, it is called again a little later.
    /// </summary>
    public async Task<WatchEnd> RunAsync(AccountId accountId, Func<CancellationToken, Task<bool>> onChange, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onChange);
        using var watch = new Watch(accountId, _awake, _time);
        _watches[watch] = 0;
        try
        {
            return await RunAsync(watch, accountId, onChange, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _watches.TryRemove(watch, out _);
        }
    }

    private async Task<WatchEnd> RunAsync(Watch watch, AccountId accountId, Func<CancellationToken, Task<bool>> onChange, CancellationToken cancellationToken)
    {
        var failures = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_pace.Listens)
            {
                watch.Rest();
                await _pace.WhenListeningAsync(cancellationToken).ConfigureAwait(false);

                // The failures from before say nothing about now.
                failures = 0;
            }

            var ended = new InboxWait(InboxChange.Unsupported);
            var renew = watch.Begin();
            if (!_pace.Listens)
            {
                // Asked to rest just before it began: the end asked for was forgotten with the former wait.
                continue;
            }

            SyncReport report;
            try
            {
                var known = Newest(_inboxes.Read(accountId), watch.Reported) ?? NotRead;
                report = await _access.ListenAsync(
                    accountId,
                    async (session, signedInFor, ct) =>
                    {
                        ended = await session.WaitForInboxChangeAsync(
                            new InboxWatch(watch.Plan(signedInFor), known) { Renew = renew, Waiting = watch.OnWaiting, Woken = watch.OnWoken },
                            ct).ConfigureAwait(false);
                        return new SyncReport(SyncStatus.Success);
                    },
                    cancellationToken).ConfigureAwait(false);
                if (report.Succeeded && ended.Change != InboxChange.Unsupported)
                {
                    if (ended.Change == InboxChange.Changed)
                    {
                        LogChange(accountId);
                        if (!await onChange(cancellationToken).ConfigureAwait(false))
                        {
                            // The message is there and could not be read: it is not left to the next periodic synchronization.
                            failures = await watch.PauseAsync(RetryDelay(failures + 1), cancellationToken).ConfigureAwait(false) ? 0 : failures + 1;
                            continue;
                        }

                        watch.Reported = ended.Inbox ?? watch.Reported;
                    }

                    failures = 0;
                    continue;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // A failure nobody expected (a bug, the local storage) must not stop watching while Shirmail runs.
                LogUnexpected(accountId, ex.GetType().Name);
                report = new SyncReport(SyncStatus.ServerError);
            }

            if (watch.HasNetworkChanged && report.Status == SyncStatus.ServerError)
            {
                // What failed belonged to the former network and says nothing about this one.
                failures = 0;
                continue;
            }

            switch (report.Status)
            {
                case SyncStatus.Success:
                    LogUnsupported(accountId);
                    return WatchEnd.Unsupported;
                case SyncStatus.AccountNotFound:
                    return WatchEnd.AccountNotFound;
                case SyncStatus.ServerError:
                case SyncStatus.SecretVaultUnavailable:
                    // The secrets of the device can be out of reach for a moment (it has just started).
                    if (watch.Lost(report.ServerOutcome == ProbeOutcome.Timeout))
                    {
                        failures = 0;
                        continue;
                    }

                    failures++;
                    if (await watch.PauseAsync(RetryDelay(failures), cancellationToken).ConfigureAwait(false))
                    {
                        // The network came back: the earlier failures say nothing about this one.
                        failures = 0;
                    }

                    continue;
                default:
                    return WatchEnd.NeedsUser;
            }
        }
    }

    /// <summary>What was last read, or last reported and read: the same change is never reported twice.</summary>
    private static InboxMark? Newest(InboxMark? read, InboxMark? reported) =>
        read is null || (reported is not null && (reported.UidValidity != read.UidValidity || reported.UidNext > read.UidNext)) ? reported ?? read : read;

    internal static TimeSpan RetryDelay(int failures) =>
        TimeSpan.FromSeconds(Math.Min(5 * Math.Pow(2, Math.Min(Math.Max(failures, 1) - 1, 6)), MaxRetryDelay.TotalSeconds));

    [LoggerMessage(Level = LogLevel.Information, Message = "INBOX change announced by the server for account {AccountId}")]
    private partial void LogChange(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Watching the INBOX of account {AccountId} failed ({ExceptionType}); tried again later")]
    private partial void LogUnexpected(AccountId accountId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Information, Message = "IMAP IDLE not supported for account {AccountId}; periodic synchronization only")]
    private partial void LogUnsupported(AccountId accountId);

    /// <summary>One account being watched: when it must be looked at again, and the device kept awake while it is.</summary>
    private sealed class Watch(AccountId accountId, IDeviceAwake awake, TimeProvider time) : IDisposable
    {
        public AccountId AccountId { get; } = accountId;

        private readonly Lock _gate = new();
        private CancellationTokenSource _wake = new();
        private IDisposable? _held;
        private DateTimeOffset? _waitingSince;
        private DateTimeOffset? _due;
        private TimeSpan _lasts = WatchInbox.RenewEvery;
        private bool _networkChanged;
        private bool _disposed;

        /// <summary>How often this network needs its connections renewed.</summary>
        public TimeSpan RenewEvery { get; private set; } = WatchInbox.RenewEvery;

        /// <summary>The inbox as it was when a change was last reported from it.</summary>
        public InboxMark? Reported { get; set; }

        /// <summary>When the wait must be renewed, or the connection tried again; null while something is being done.</summary>
        public DateTimeOffset? Due
        {
            get
            {
                lock (_gate)
                {
                    return _due;
                }
            }
        }

        /// <summary>The network changed since <see cref="Begin"/>.</summary>
        public bool HasNetworkChanged
        {
            get
            {
                lock (_gate)
                {
                    return _networkChanged;
                }
            }
        }

        /// <summary>A new connection or a new wait begins; the token ends it early.</summary>
        public CancellationToken Begin()
        {
            lock (_gate)
            {
                Hold();
                _waitingSince = null;
                _due = null;
                _networkChanged = false;
                if (_wake.IsCancellationRequested)
                {
                    _wake.Dispose();
                    _wake = new CancellationTokenSource();
                }

                return _wake.Token;
            }
        }

        /// <summary>
        /// How long the wait that begins lasts: as long as this network allows, and no longer than its connection stays
        /// signed in (<paramref name="signedInFor"/>, null: no end).
        /// </summary>
        public TimeSpan Plan(TimeSpan? signedInFor)
        {
            lock (_gate)
            {
                return _lasts = signedInFor is { } left && left < RenewEvery ? left : RenewEvery;
            }
        }

        /// <summary>The server is about to be waited for: the device may sleep.</summary>
        public void OnWaiting()
        {
            lock (_gate)
            {
                _waitingSince = time.GetUtcNow();
                _due = _waitingSince + _lasts;
                Release();
            }
        }

        /// <summary>The wait ends, whatever the reason: the device stays awake until the next one.</summary>
        public void OnWoken()
        {
            lock (_gate)
            {
                _due = null;
                Hold();
            }
        }

        /// <summary>Nothing is waited for until <see cref="Begin"/>: nothing is due, and the device may sleep.</summary>
        public void Rest()
        {
            lock (_gate)
            {
                _due = null;
                _waitingSince = null;
                Release();
            }
        }

        /// <summary>Ends the wait, or the delay before the next attempt, whenever it was to be renewed.</summary>
        public void End()
        {
            CancellationTokenSource wake;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                if (_due is not null)
                {
                    Hold();
                }

                wake = _wake;
            }

            Cancel(wake);
        }

        public void Wake(DateTimeOffset limit, bool networkChanged)
        {
            CancellationTokenSource wake;
            lock (_gate)
            {
                if (_disposed || (!networkChanged && !(_due <= limit)))
                {
                    return;
                }

                _networkChanged |= networkChanged;
                if (networkChanged)
                {
                    // What was learnt about the former network does not hold for this one.
                    RenewEvery = WatchInbox.RenewEvery;
                }

                if (_due is not null)
                {
                    Hold();
                }

                wake = _wake;
            }

            Cancel(wake);
        }

        private static void Cancel(CancellationTokenSource wake)
        {
            try
            {
                // Ending the wait writes to the server: never on the thread of the caller, which may be the interface.
                _ = wake.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
                // Replaced or ended meanwhile.
            }
        }

        /// <summary>
        /// The connection failed: true when it had been waiting long enough to be made again at once. One that no longer
        /// answered (<paramref name="silent"/>) was dropped without a word by the network: the next ones are renewed sooner.
        /// </summary>
        public bool Lost(bool silent)
        {
            lock (_gate)
            {
                if (_waitingSince is not { } since || time.GetUtcNow() - since < ProvenWait)
                {
                    return false;
                }

                if (silent)
                {
                    RenewEvery = TimeSpan.FromTicks(Math.Max(ShortestRenewal.Ticks, RenewEvery.Ticks / 2));
                }

                return true;
            }
        }

        /// <summary>Waits before the next attempt, the device allowed to sleep; true when the network changed meanwhile.</summary>
        public async Task<bool> PauseAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            CancellationToken wake;
            lock (_gate)
            {
                if (_wake.IsCancellationRequested && !_networkChanged)
                {
                    _wake.Dispose();
                    _wake = new CancellationTokenSource();
                }

                wake = _wake.Token;
                _due = time.GetUtcNow() + delay;
                Release();
            }

            using var either = CancellationTokenSource.CreateLinkedTokenSource(wake, cancellationToken);
            try
            {
                await Task.Delay(delay, time, either.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Woken up before the end.
            }

            lock (_gate)
            {
                return _networkChanged;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                Release();
                _wake.Dispose();
            }
        }

        private void Hold()
        {
            if (!_disposed)
            {
                _held?.Dispose();
                _held = awake.Hold(LongestWork);
            }
        }

        private void Release()
        {
            _held?.Dispose();
            _held = null;
        }
    }
}

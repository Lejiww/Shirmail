// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// Background work of the shell: the periodic synchronization, the IMAP IDLE watchers, the scheduled sending and
/// snoozed messages, and the download ahead. Each loop survives a failed pass: the failure is traced (its type
/// only), counted, and the loop goes on.
/// </summary>
public sealed partial class ShellViewModel
{
    /// <summary>How long a watcher that failed waits before it starts again.</summary>
    public static readonly TimeSpan WatcherRetryDelay = TimeSpan.FromSeconds(30);

    private int _consecutiveFailures;
    private int _backgroundFailures;

    // Completed to wake the synchronization loop early (network back). Replaced, never disposed: the
    // network monitor raises its event on a thread of the system, at any moment.
    private TaskCompletionSource _wakeSignal = NewWakeSignal();

    // Completed when the interval between two checks may have changed. Replaced, never disposed, as the one above.
    private TaskCompletionSource _paceSignal = NewWakeSignal();

    // One IMAP IDLE watcher per account (new mail at once); periodic synchronization remains the fallback.
    private CancellationTokenSource? _watchers;

    // INBOX download ahead of each account (one batch at a time per account).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<AccountId, Task> _inboxPrefetch = new();

    // Folder shown of each account being downloaded ahead, and how to stop it when another one is opened.
    private readonly Dictionary<AccountId, (Domain.Mail.FolderId Folder, CancellationTokenSource Stop, Task Running)> _folderPrefetch = [];

    // Synchronization followed by the sorting of the new mail (sender lists, rules, automatic clean-up).
    private SynchronizeAndSort SyncAndSort => _syncAndSort ??= _services.SyncAndSort ?? new SynchronizeAndSort(_services.Sync, _services.Senders, _services.Rules);

    private SynchronizeAndSort? _syncAndSort;

    private static TaskCompletionSource NewWakeSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Failed passes of the background loops since the window opened (diagnostics and tests).</summary>
    internal int BackgroundFailures => Volatile.Read(ref _backgroundFailures);

    private void RecordBackgroundFailure(string loop, Exception exception)
    {
        Interlocked.Increment(ref _backgroundFailures);
        Trace.TraceWarning("Background loop {0} failed: {1}", loop, exception.GetType().FullName);
    }

    private static void StopQuietly(CancellationTokenSource stop)
    {
        try
        {
            stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Finished meanwhile.
        }
    }

    private PrefetchOptions DownloadOptions => PrefetchOptions.From(_services.Preferences.Current);

    /// <summary>Downloads the newest INBOX messages in the background, so that opening them is immediate.</summary>
    private void Prefetch(AccountId accountId)
    {
        if (!_services.Preferences.Current.DownloadAhead || (_inboxPrefetch.TryGetValue(accountId, out var current) && !current.IsCompleted))
        {
            return;
        }

        var token = _autoSync?.Token ?? CancellationToken.None;
        var options = DownloadOptions;

        // From now on: the connection of the check that asks for this download serves it too.
        var work = _services.Access?.BeginWork();
        var running = Task.Run(async () =>
        {
            // Out of sight, the device would fall asleep in the middle.
            using var awake = _services.Awake.Hold(WatchInbox.LongestWork);
            await using var _ = work;
            try
            {
                await _services.Mail.PrefetchInboxAsync(accountId, options, token);
                await ApplyReceivedRepliesAsync(token);
            }
            catch (OperationCanceledException)
            {
                // Window closed.
            }
        }, CancellationToken.None);
        _inboxPrefetch[accountId] = running;
        UiTasks.Observe(running);
    }

    public void RequestPrefetch(AccountId accountId, Domain.Mail.FolderId folderId)
    {
        var preferences = _services.Preferences.Current;
        if (!preferences.DownloadAhead)
        {
            return;
        }

        if (_folderPrefetch.TryGetValue(accountId, out var current))
        {
            if (!current.Running.IsCompleted)
            {
                if (current.Folder == folderId)
                {
                    return;
                }

                StopQuietly(current.Stop);
            }
        }

        // INBOX is prefetched only after a synchronization, never by two batches at once.
        var isInbox = Mailbox?.SelectedFolder?.Folder is { Role: Domain.Mail.SpecialFolder.Inbox } shown && shown.Id == folderId;
        if (isInbox)
        {
            Prefetch(accountId);
            return;
        }

        if (preferences.DownloadAheadScope == DownloadAheadScope.Inbox)
        {
            return;
        }

        var stop = CancellationTokenSource.CreateLinkedTokenSource(_autoSync?.Token ?? CancellationToken.None);
        var options = PrefetchOptions.From(preferences);
        var running = Task.Run(async () =>
        {
            try
            {
                await _services.Mail.PrefetchFolderAsync(accountId, folderId, options, stop.Token);
                await ApplyReceivedRepliesAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                // Another folder opened, or the window closed.
            }
            finally
            {
                stop.Dispose();
            }
        }, CancellationToken.None);
        _folderPrefetch[accountId] = (folderId, stop, running);
        UiTasks.Observe(running);
    }

    /// <summary>Answers to meetings in the messages just downloaded go to the calendar without opening them.</summary>
    private Task ApplyReceivedRepliesAsync(CancellationToken cancellationToken) =>
        _services.Calendar?.Meetings is { } meetings ? meetings.ApplyReceivedRepliesAsync(cancellationToken) : Task.CompletedTask;

    /// <summary>The download ahead of the folder shown for an account, if any (tests).</summary>
    internal Task? FolderPrefetch(AccountId accountId) => _folderPrefetch.TryGetValue(accountId, out var current) ? current.Running : null;

    /// <summary>The download ahead of INBOX after a synchronization, if one runs (tests).</summary>
    internal Task? InboxPrefetch(AccountId accountId) => _inboxPrefetch.TryGetValue(accountId, out var running) ? running : null;

    /// <summary>
    /// One pass of the automatic synchronization over every account, asked by the system while the application is
    /// out of sight (a phone wakes it up from time to time): new mail is notified as in the window.
    /// </summary>
    public async Task CheckMailAsync(CancellationToken cancellationToken)
    {
        if (CheckedRecently())
        {
            return;
        }

        if (SyncNowCommand.CanExecute(null))
        {
            await SyncNowCommand.ExecuteAsync(null);
        }

        await SyncOtherAccountsAsync(cancellationToken);
        MarkCheckEnded();
    }

    /// <summary>
    /// The device slept, its timers stopped, and the system woke it up: what is due is done now (reminders, snoozed and
    /// scheduled messages, connections to renew), then the mail is checked when asked for and a network is there: once it
    /// comes back, <see cref="OnNetworkAvailable"/> makes up for the check.
    /// </summary>
    public async Task CatchUpAsync(bool checksMail, CancellationToken cancellationToken)
    {
        await using var work = _services.Access?.BeginWork();
        _services.Watch.Renew(all: false);
        await RunPassAsync("reminders", () => CheckRemindersAsync(cancellationToken), cancellationToken);
        await RunPassAsync("snoozed", () => WakeSnoozedAsync(cancellationToken), cancellationToken);
        await RunPassAsync("scheduled", () => SendScheduledAsync(cancellationToken), cancellationToken);
        if (!checksMail || !_services.Pace.CanCheck)
        {
            return;
        }

        await RunPassAsync("sync", () => CheckMailAsync(cancellationToken), cancellationToken);
        await SyncCalendarsIfDueAsync(withMail: true, cancellationToken);
    }

    /// <summary>
    /// How long the device may sleep before something kept for later is due (a reminder, a snoozed or scheduled message, a
    /// connection to renew), at most <paramref name="atMost"/>.
    /// </summary>
    public async Task<TimeSpan> UntilNextDueAsync(TimeSpan atMost, CancellationToken cancellationToken)
    {
        var now = _services.Time.GetUtcNow();
        var next = now + atMost;
        if (_services.Watch.UntilNextRenewal() is { } renewal)
        {
            Earlier(now + renewal);
        }

        Earlier(await _services.Send.NextScheduledAsync(cancellationToken));
        if (_services.Snooze is { } snooze)
        {
            Earlier(await snooze.NextAsync(cancellationToken));
        }

        if (_services.Calendar?.Reminders is { } reminders)
        {
            Earlier(await reminders.NextAsync(next, cancellationToken));
        }

        return next > now ? next - now : TimeSpan.Zero;

        void Earlier(DateTimeOffset? due)
        {
            if (due < next)
            {
                next = due.Value;
            }
        }
    }

    // When the last automatic check of every account ended (ticks of the shell's clock, 0: none yet).
    private long _lastCheckEnded;

    /// <summary>
    /// Part of the interval of the settings under which an automatic check is skipped: on a phone, the window's own
    /// schedule and the system's (alarm, periodic job) all ask at that interval, and one check per interval does the work.
    /// </summary>
    internal const double MinCheckSpacing = 0.6;

    /// <summary>Time between two automatic checks: the interval of the settings, or more when the device asks for it.</summary>
    public TimeSpan CheckInterval => _services.Pace.CheckInterval(_services.Preferences.Current.MailCheckInterval());

    /// <summary>Time since the last automatic check of every account ended (null: none yet).</summary>
    public TimeSpan? SinceLastCheck =>
        Interlocked.Read(ref _lastCheckEnded) is var last and not 0 ? TimeSpan.FromTicks(_services.Time.GetUtcNow().UtcTicks - last) : null;

    /// <summary>Whether an automatic check of every account ended a moment ago (less than <see cref="MinCheckSpacing"/> of the interval).</summary>
    public bool CheckedRecently() => SinceLastCheck < CheckInterval * MinCheckSpacing;

    private void MarkCheckEnded() => Interlocked.Exchange(ref _lastCheckEnded, _services.Time.GetUtcNow().UtcTicks);

    /// <summary>Background pass over the accounts that are not displayed (sending and receiving).</summary>
    internal async Task SyncOtherAccountsAsync(CancellationToken cancellationToken)
    {
        // The unified inbox already synchronizes every account; the others run in parallel.
        var others = Mailbox?.IsUnified == true
            ? []
            : Accounts.Select(a => a.Account).Where(a => a.Id != Mailbox?.Account.Id).ToList();
        var reports = await Task.WhenAll(others.Select(account => SendAndSyncAsync(account.Id, null, null, cancellationToken)));
        foreach (var (account, report) in others.Zip(reports))
        {
            RecordHealth(account.Id, report.Report);
            await NotifyNewMessagesAsync(account, report, cancellationToken);
            Prefetch(account.Id);
        }

        await RefreshAccountCountersAsync(cancellationToken);
    }

    /// <summary>
    /// Sends what waits in the outbox of an account, then synchronizes it and sorts its new mail (off the UI thread).
    /// </summary>
    private Task<SortedSyncReport> SendAndSyncAsync(AccountId accountId, Domain.Mail.FolderId? folderId, IProgress<SyncProgress>? progress, CancellationToken cancellationToken) => Task.Run(
        async () =>
        {
            await _services.OutboxProcessor.SendPendingAsync(accountId, cancellationToken);
            return await SyncAndSort.ExecuteAsync(accountId, folderId, progress, cancellationToken);
        },
        cancellationToken);

    /// <summary>Delay before the next automatic pass: regular interval, shorter retries after failures.</summary>
    internal TimeSpan NextSyncDelay()
    {
        // The interval chosen in the settings (every few minutes by default).
        var interval = CheckInterval;
        var failures = Volatile.Read(ref _consecutiveFailures);
        if (failures == 0)
        {
            return interval;
        }

        var seconds = 30 * Math.Pow(2, Math.Min(failures - 1, 4));
        return TimeSpan.FromSeconds(Math.Min(seconds, interval.TotalSeconds));
    }

    private void OnNetworkAvailable(object? sender, EventArgs e)
    {
        // Network back: wake the synchronization loop right away (raised on a thread of the system). While nothing
        // listens, a network that comes and goes (a train) does not bring the checks closer: only a failed one is redone.
        var failures = Interlocked.Exchange(ref _consecutiveFailures, 0);
        if (_services.Pace.Listens || failures > 0 || !CheckedRecently())
        {
            Volatile.Read(ref _wakeSignal).TrySetResult();
        }

        // The connections waiting for new mail belong to the network that is gone.
        _services.Watch.Renew(all: true);
    }

    /// <summary>The device allows more, or less, than a moment ago (raised on a thread of the system, or on the one of the interface).</summary>
    private void OnPaceChanged(object? sender, EventArgs e)
    {
        Volatile.Read(ref _paceSignal).TrySetResult();
        if (!_services.Pace.IsSparing)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (Accounts.Any(a => _services.Sync.IsBehind(a.Account.Id)))
                {
                    // Back in sight: what the checks left aside meanwhile (counters, folders, Sent) is read now.
                    Volatile.Read(ref _wakeSignal).TrySetResult();
                }
            });
        }
    }

    /// <summary>Waits for the next automatic pass, or less when the network or the user comes back (then true).</summary>
    private async Task<bool> WaitForNextPassAsync(CancellationToken cancellationToken)
    {
        var since = _services.Time.GetUtcNow();
        while (true)
        {
            var wake = Volatile.Read(ref _wakeSignal);
            var pace = Volatile.Read(ref _paceSignal);
            var left = since + NextSyncDelay() - _services.Time.GetUtcNow();
            using (var over = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var delay = Task.Delay(left > TimeSpan.Zero ? left : TimeSpan.Zero, _services.Time, over.Token);
                await Task.WhenAny(delay, wake.Task, pace.Task);
                cancellationToken.ThrowIfCancellationRequested();
                if (wake.Task.IsCompleted)
                {
                    // Woken up early: the next wait starts from a fresh signal.
                    Interlocked.CompareExchange(ref _wakeSignal, NewWakeSignal(), wake);
                    await over.CancelAsync();
                    return true;
                }

                if (delay.IsCompleted)
                {
                    return false;
                }

                await over.CancelAsync();
            }

            // Another interval holds from now on, counted from the same moment.
            Interlocked.CompareExchange(ref _paceSignal, NewWakeSignal(), pace);
        }
    }

    /// <summary>(Re)starts one INBOX watcher per account, for example after an account was added or removed.</summary>
    private void StartWatchers()
    {
        _watchers?.Cancel();
        _watchers?.Dispose();
        _watchers = new CancellationTokenSource();
        var token = _watchers.Token;
        foreach (var account in Accounts.Select(a => a.Account.Id).ToList())
        {
            UiTasks.Observe(Task.Run(() => WatchAsync(account, token), CancellationToken.None));
        }
    }

    /// <summary>Watches the INBOX of an account until the window closes; a watcher that fails starts again a little later.</summary>
    private async Task WatchAsync(AccountId account, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if ((await _services.Mail.GetArrivalsAsync(account, 0, token)).Keys.Count > 0)
                    {
                        // Read but not told: the pass that read them was stopped before its end.
                        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => SyncInboxAsync(account, token));
                    }

                    await _services.Watch.RunAsync(
                        account,
                        ct => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => SyncInboxAsync(account, ct)),
                        token);
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
#pragma warning disable CA1031 // Boundary of a background loop: a failed watcher starts again.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    RecordBackgroundFailure("watch", ex);
                }

                await Task.Delay(WatcherRetryDelay, _services.Time, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Window closed or accounts reloaded.
        }
    }

    /// <summary>The server announced a change in the INBOX of an account: synchronize it and refresh what is shown.</summary>
    /// <returns>Whether the server could be read.</returns>
    internal async Task<bool> SyncInboxAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        if (Accounts.FirstOrDefault(a => a.Account.Id == accountId) is not { } item)
        {
            return true;
        }

        // The same sorting as every pass: blocked senders, rules and clean-up apply before anything is notified.
        var sorted = await Task.Run(() => SyncAndSort.ExecuteAsync(accountId, cancellationToken), cancellationToken);
        var report = sorted.Report;
        RecordHealth(accountId, report);
        if (Mailbox is { } mailbox && (mailbox.Account.Id == accountId || mailbox.IsUnified))
        {
            if (!SyncNowCommand.IsRunning)
            {
                // Beside a pass still running, the indicator stays the one of that pass.
                ApplyReport(report);
            }

            await mailbox.RefreshFromCacheAsync(cancellationToken);
        }

        await RefreshAccountCountersAsync(cancellationToken);
        await NotifyNewMessagesAsync(item.Account, sorted, cancellationToken);
        Prefetch(accountId);
        return report.Succeeded;
    }

    private void StartAutoSync()
    {
        StartReminders();
        StartWatchers();
        _autoSync?.Cancel();
        _autoSync?.Dispose();
        _autoSync = new CancellationTokenSource();
        var token = _autoSync.Token;
        UiTasks.Observe(Task.Run(() => AutoSyncLoopAsync(token), CancellationToken.None));

        // Scheduled drafts leave on time while Shirmail is open (and at the first check after it starts).
        UiTasks.Observe(Task.Run(() => ScheduledLoopAsync(token), CancellationToken.None));
    }

    private async Task AutoSyncLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var networkBack = await WaitForNextPassAsync(token);
                if (!networkBack && Volatile.Read(ref _consecutiveFailures) == 0 && CheckedRecently())
                {
                    // Checked a moment ago at the system's request (phone): this one would read the same.
                    continue;
                }

                if (!networkBack && !_services.Pace.CanCheck)
                {
                    // No network (phone): the check is made as soon as there is one.
                    continue;
                }

                try
                {
                    await using var work = _services.Access?.BeginWork();
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        if (networkBack && SyncNowCommand.ExecutionTask is { IsCompleted: false } ending)
                        {
                            // A pass begun on the former network ends without an answer: another one follows it.
                            await ending;
                        }

                        if (SyncNowCommand.CanExecute(null))
                        {
                            await SyncNowCommand.ExecuteAsync(null);
                        }
                    });
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => SyncOtherAccountsAsync(token));
                    MarkCheckEnded();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
#pragma warning disable CA1031 // Boundary of a background loop: the next pass tries again.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    RecordBackgroundFailure("sync", ex);
                    Interlocked.Increment(ref _consecutiveFailures);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Window closed.
        }
    }

    /// <summary>Every <see cref="ScheduledCheckInterval"/>: the scheduled drafts, then the snoozed messages, one pass at a time.</summary>
    private async Task ScheduledLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                // Awaited: a slow pass delays the next one instead of running beside it.
                await RunPassAsync("scheduled", () => SendScheduledAsync(token), token);
                await RunPassAsync("snoozed", () => WakeSnoozedAsync(token), token);
                await Task.Delay(ScheduledCheckInterval, _services.Time, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Window closed.
        }
    }

    /// <summary>One pass of a background loop on the UI thread; a failure is traced and counted, never fatal.</summary>
    internal async Task RunPassAsync(string loop, Func<Task> pass, CancellationToken token)
    {
        try
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(pass);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Boundary of a background loop: the next pass tries again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            RecordBackgroundFailure(loop, ex);
        }
    }
}

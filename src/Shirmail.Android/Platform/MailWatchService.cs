// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;

namespace Shirmail.Android.Platform;

/// <summary>
/// Keeps Shirmail listening for mail while the phone sleeps, with no server of ours: a service of the foreground
/// (with its quiet notification, as Android requires) keeps the application alive, so that the servers announcing
/// new mail are heard at once. Started by Android with nothing on screen (the phone restarted, Shirmail was stopped to
/// make room), it starts Shirmail out of sight. The timers of a sleeping phone stand still: an alarm wakes it up at the
/// next thing to do, whether the check of the settings, a connection to renew, a reminder, a snoozed or a scheduled
/// message. With the screen off on mobile data, the servers are not listened to and the checks are further apart,
/// unless the user prefers instant mail (<see cref="MailPace"/>). The periodic job of <see cref="MailCheckJob"/> stays as a safety net.
/// </summary>
[Service(Name = "io.github.lejiww.shirmail.MailWatchService", Exported = false,
    ForegroundServiceType = ForegroundService.TypeRemoteMessaging)]
public sealed class MailWatchService : Service
{
    public const string ChannelId = "mail.watch";
    private const string ActionCheck = "io.github.lejiww.shirmail.CHECK_MAIL";
    private const int NotificationId = 7001;
    private const int AlarmRequest = 7002;

    /// <summary>An alarm no closer than this: something overdue that cannot be done must not keep the phone awake.</summary>
    private static readonly TimeSpan ShortestSleep = TimeSpan.FromSeconds(30);

    /// <summary>Time left to Android to start the service itself, once it has started Shirmail.</summary>
    private static readonly TimeSpan StartMargin = TimeSpan.FromSeconds(10);

    /// <summary>A check this close to its time is done with what woke the phone up.</summary>
    private static readonly TimeSpan CheckMargin = TimeSpan.FromSeconds(20);

    private static int _working;

    // When the mail was last checked, on the clock that goes on while the phone sleeps (0: not yet).
    private static long _lastCheck;

    /// <summary>
    /// Starts the service, or brings it up to date (its notification, its next alarm). Android allows it from the
    /// screen, after a restart of the phone, and at any time once Shirmail is left out of the battery optimization.
    /// </summary>
    public static void Start(Context context)
    {
        try
        {
            var intent = new Intent(context, typeof(MailWatchService));
            context.StartForegroundService(intent);
        }
#pragma warning disable CA1031 // Refused by the system (battery saver of some phones): the periodic job remains.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("Mail watch not started: {0}", ex.GetType().FullName);
        }
    }

    /// <summary>
    /// Shirmail has just been started, for whatever reason. After it was stopped (a crash, a lack of memory), Android
    /// starts it again with its service, then stops that service at once when Shirmail had been out of sight for a while:
    /// an alarm brings it back. The service, once it runs, plans the next one instead.
    /// </summary>
    public static void EnsureStarted(Context context) => WakeUpAfter(context, StartMargin);

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        ShowForeground();
        // Before anything else: whatever happens to the work, the phone wakes up again.
        WakeUpIn(this, UntilNextCheck());
        if (intent?.Action == ActionCheck || !AndroidComposition.IsRunning)
        {
            Work(this);
        }
        else
        {
            UiTasks.Observe(PlanAsync(this));
        }

        return StartCommandResult.Sticky;
    }

    /// <summary>The interval of the settings, as the notification says it: it only shows while the screen is on.</summary>
    private static TimeSpan ChosenInterval =>
        AndroidComposition.Startup?.Preferences.Current.MailCheckInterval() ?? MailCheckJob.Interval;

    private static TimeSpan Interval => AndroidComposition.Pace?.CheckInterval(ChosenInterval) ?? ChosenInterval;

    /// <summary>What the phone allows has changed, and with it the next time it must wake up.</summary>
    internal static void PlanAgain(Context context)
    {
        if (AndroidComposition.IsRunning)
        {
            UiTasks.Observe(Task.Run(() => PlanAsync(context)));
        }
    }

    private void ShowForeground()
    {
        if (GetSystemService(NotificationService) is not NotificationManager manager)
        {
            return;
        }

        var localizer = Localizer.Current;
        manager.CreateNotificationChannel(new NotificationChannel(ChannelId, localizer?["phone.watch.channel"] ?? "Mail check", NotificationImportance.Min)
        {
            LockscreenVisibility = NotificationVisibility.Secret,
        });
        var minutes = (int)Math.Max(1, ChosenInterval.TotalMinutes);
        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)).AddFlags(ActivityFlags.SingleTop), PendingIntentFlags.Immutable);
        var notification = new Notification.Builder(this, ChannelId)
            .SetSmallIcon(Resource.Drawable.ic_envelope)
            // On its own: put together with a new message, both would show as two short lines.
            .SetGroup(ChannelId)
            .SetContentTitle(localizer?.Plural("phone.watch.text", minutes) ?? "Shirmail")
            .SetOngoing(true)
            .SetShowWhen(false)
            .SetCategory(Notification.CategoryService)
            .SetContentIntent(open)
            .Build();
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            StartForeground(NotificationId, notification, ForegroundService.TypeRemoteMessaging);
        }
        else
        {
            StartForeground(NotificationId, notification);
        }
    }

    /// <summary>What is due is done, unless it is being done; the phone stays awake until then.</summary>
    private static void Work(Context context)
    {
        if (Interlocked.Exchange(ref _working, 1) == 1)
        {
            return;
        }

        var awake = new AndroidAwake(context).Hold(MailCheckJob.PassTimeout);
        _ = Task.Run(async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(MailCheckJob.PassTimeout);
                await WorkAsync(UntilNextCheck() <= CheckMargin, timeout.Token);
                await PlanAsync(context);
            }
            catch (System.OperationCanceledException)
            {
                // Out of time: the next pass goes on.
            }
#pragma warning disable CA1031 // Boundary of a background pass: a failure never takes the application down.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                System.Diagnostics.Trace.TraceWarning("Mail watch check failed: {0}", ex.GetType().FullName);
            }
            finally
            {
                awake.Dispose();
                Interlocked.Exchange(ref _working, 0);
            }
        });
    }

    /// <summary>One pass of the work out of sight, with the check of the mail when <paramref name="checksMail"/>.</summary>
    internal static async Task WorkAsync(bool checksMail, CancellationToken cancellationToken)
    {
        if (checksMail)
        {
            // One that ended a moment ago is not done again: the next one counts from it.
            var since = AndroidComposition.Shell is { } shell && shell.CheckedRecently() ? shell.SinceLastCheck ?? TimeSpan.Zero : TimeSpan.Zero;
            Interlocked.Exchange(ref _lastCheck, SystemClock.ElapsedRealtime() - (long)since.TotalMilliseconds);
        }

        await AndroidComposition.CatchUpAsync(checksMail, cancellationToken);
    }

    private static TimeSpan UntilNextCheck()
    {
        var last = Interlocked.Read(ref _lastCheck);
        return last == 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Max(0, last + (long)Interval.TotalMilliseconds - SystemClock.ElapsedRealtime()));
    }

    /// <summary>The next alarm, at the first thing to do.</summary>
    private static async Task PlanAsync(Context context)
    {
        var check = UntilNextCheck();
        WakeUpIn(context, await AndroidComposition.UntilNextDueAsync(check > TimeSpan.Zero ? check : Interval, CancellationToken.None));
    }

    private static void WakeUpIn(Context context, TimeSpan delay) => WakeUpAfter(context, delay > ShortestSleep ? delay : ShortestSleep);

    /// <summary>Wakes the phone up after <paramref name="delay"/>, even while it is idle.</summary>
    private static void WakeUpAfter(Context context, TimeSpan delay)
    {
        if (context.GetSystemService(AlarmService) is not AlarmManager alarms)
        {
            return;
        }

        var intent = new Intent(context, typeof(MailWatchService)).SetAction(ActionCheck);
        var at = SystemClock.ElapsedRealtime() + (long)delay.TotalMilliseconds;
        var wake = PendingIntent.GetForegroundService(context, AlarmRequest, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
        if (!OperatingSystem.IsAndroidVersionAtLeast(31) || alarms.CanScheduleExactAlarms())
        {
            alarms.SetExactAndAllowWhileIdle(AlarmType.ElapsedRealtimeWakeup, at, wake);
        }
        else
        {
            alarms.SetAndAllowWhileIdle(AlarmType.ElapsedRealtimeWakeup, at, wake);
        }
    }
}

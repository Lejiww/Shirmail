// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Shirmail.Desktop.Localization;

namespace Shirmail.Android.Platform;

/// <summary>
/// Keeps Shirmail listening for mail while the phone sleeps, with no server of ours: a service of the foreground
/// (with its quiet notification, as Android requires) keeps the application alive, so that the servers announcing
/// new mail are heard at once, and an alarm allowed while the phone is idle wakes the check up at the interval
/// chosen in the settings. The periodic job of <see cref="MailCheckJob"/> stays as a safety net.
/// </summary>
[Service(Name = "io.github.lejiww.shirmail.MailWatchService", Exported = false,
    ForegroundServiceType = ForegroundService.TypeRemoteMessaging)]
public sealed class MailWatchService : Service
{
    public const string ChannelId = "mail.watch";
    private const string ActionCheck = "io.github.lejiww.shirmail.CHECK_MAIL";
    private const int NotificationId = 7001;
    private const int AlarmRequest = 7002;

    private static int _checking;

    /// <summary>Starts the service (from the activity, while Shirmail is on screen: Android allows it then).</summary>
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

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        ShowForeground();
        if (intent?.Action == ActionCheck)
        {
            Check();
        }

        ScheduleNext();
        return StartCommandResult.Sticky;
    }

    private static TimeSpan Interval =>
        AndroidComposition.Startup?.Preferences.Current.MailCheckInterval() ?? MailCheckJob.Interval;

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
        var minutes = (int)Math.Max(1, Interval.TotalMinutes);
        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)).AddFlags(ActivityFlags.SingleTop), PendingIntentFlags.Immutable);
        var notification = new Notification.Builder(this, ChannelId)
            .SetSmallIcon(Resource.Drawable.icon)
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

    /// <summary>One check, unless one is running; the phone stays awake until it is done.</summary>
    private void Check()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1)
        {
            return;
        }

        var power = GetSystemService(PowerService) as PowerManager;
        var wake = power?.NewWakeLock(WakeLockFlags.Partial, "shirmail:mailcheck");
        wake?.Acquire((long)MailCheckJob.PassTimeout.TotalMilliseconds);
        _ = Task.Run(async () =>
        {
            using var timeout = new CancellationTokenSource(MailCheckJob.PassTimeout);
            try
            {
                await MailCheckJob.CheckAsync(timeout.Token);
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
                if (wake?.IsHeld == true)
                {
                    wake.Release();
                }

                Interlocked.Exchange(ref _checking, 0);
            }
        });
    }

    /// <summary>The next check, at the interval of the settings, allowed while the phone is idle.</summary>
    private void ScheduleNext()
    {
        if (GetSystemService(AlarmService) is not AlarmManager alarms)
        {
            return;
        }

        var intent = new Intent(this, typeof(MailWatchService)).SetAction(ActionCheck);
        var at = SystemClock.ElapsedRealtime() + (long)Interval.TotalMilliseconds;
        if (!OperatingSystem.IsAndroidVersionAtLeast(31) || alarms.CanScheduleExactAlarms())
        {
            alarms.SetExactAndAllowWhileIdle(AlarmType.ElapsedRealtimeWakeup, at,
                PendingIntent.GetForegroundService(this, AlarmRequest, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!);
        }
        else
        {
            alarms.SetAndAllowWhileIdle(AlarmType.ElapsedRealtimeWakeup, at,
                PendingIntent.GetService(this, AlarmRequest, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!);
        }
    }
}

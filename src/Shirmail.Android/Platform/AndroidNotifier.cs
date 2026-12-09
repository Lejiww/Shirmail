// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using Android.App;
using Android.Content;
using Android.OS;
using Avalonia.Threading;
using Shirmail.Application.Preferences;

namespace Shirmail.Android.Platform;

/// <summary>
/// <see cref="IDesktopNotifier"/> on Android: one notification channel for mail and reminders. A press
/// brings Shirmail to the front and runs the action given with the notification. Best effort: any
/// failure is swallowed (a notification never breaks mail handling).
/// </summary>
internal sealed class AndroidNotifier : IDesktopNotifier
{
    /// <summary>
    /// High importance: a new message shows as a banner at the top of the screen, like the system's own mail.
    /// The importance of a channel cannot change once created, hence a channel of its own.
    /// </summary>
    public const string ChannelId = "mail.banner";

    /// <summary>The first channel, of default importance (no banner), removed when the new one is made.</summary>
    private const string FormerChannelId = "mail";
    public const string ActionExtra = "io.github.lejiww.shirmail.notification";

    private static readonly ConcurrentDictionary<int, Action> Pending = new();
    // Each process numbers its notifications from a different point: one started in the background must neither
    // replace those of an earlier process nor give their taps the action of another notification.
    private static int _nextId = Random.Shared.Next(1, int.MaxValue / 2);

    private readonly Context _context;
    private readonly Func<string> _channelName;

    public AndroidNotifier(Context context, Func<string> channelName)
    {
        _context = context;
        _channelName = channelName;
    }

    public void Show(string title, string body, Action? clicked = null)
    {
        try
        {
            if (_context.GetSystemService(Context.NotificationService) is not NotificationManager manager)
            {
                return;
            }

            if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            {
                manager.DeleteNotificationChannel(FormerChannelId);
                manager.CreateNotificationChannel(new NotificationChannel(ChannelId, _channelName(), NotificationImportance.High));
            }

            var id = Interlocked.Increment(ref _nextId);
            if (clicked is not null)
            {
                Pending[id] = clicked;
            }

            var intent = new Intent(_context, typeof(MainActivity));
            intent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            intent.PutExtra(ActionExtra, id);
            var pending = PendingIntent.GetActivity(_context, id, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
#pragma warning disable CA1422 // The builder without a channel serves Android 7 and older only.
            var builder = Build.VERSION.SdkInt >= BuildVersionCodes.O ? new Notification.Builder(_context, ChannelId) : new Notification.Builder(_context);
#pragma warning restore CA1422
            builder.SetSmallIcon(Resource.Drawable.icon)
                .SetContentTitle(title)
                .SetContentText(body)
                .SetStyle(new Notification.BigTextStyle().BigText(body))
                .SetCategory(Notification.CategoryEmail)
                .SetAutoCancel(true)
                .SetContentIntent(pending);
            manager.Notify(id, builder.Build());
        }
#pragma warning disable CA1031 // Best effort by contract.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Shirmail was opened by a notification: its action runs on the UI thread.</summary>
    public static void HandleIntent(Intent? intent)
    {
        if (intent is null || !intent.HasExtra(ActionExtra))
        {
            return;
        }

        var id = intent.GetIntExtra(ActionExtra, 0);
        intent.RemoveExtra(ActionExtra);
        if (Pending.TryRemove(id, out var action))
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using Android.App;
using Android.Content;
using Android.OS;
using Avalonia.Threading;
using Shirmail.Application.Preferences;
using Shirmail.Domain.Accounts;

namespace Shirmail.Android.Platform;

/// <summary>
/// <see cref="IDesktopNotifier"/> on Android: one notification channel for the accounts that share the settings of
/// all accounts, and one for each account with settings of its own, so that its sound, vibration and banner are set
/// apart in the settings of the phone. A press brings Shirmail to the front and runs the action given with the
/// notification. Best effort: any failure is swallowed (a notification never breaks mail handling).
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

    /// <summary>
    /// The channel of an account is this and its identifier. Android gives a channel made again under the same name
    /// the settings its user had chosen for it.
    /// </summary>
    private const string AccountChannelPrefix = "mail.account.";
    public const string ActionExtra = "io.github.lejiww.shirmail.notification";

    /// <summary>What the notification opens, as text: read when Shirmail had to be started again to open it.</summary>
    public const string RouteExtra = "io.github.lejiww.shirmail.route";

    /// <summary>Marks what names a message: told by the lists of Shirmail too, once it is on screen.</summary>
    private const string MailTag = "mail";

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

    public void Show(string title, string body, Action? clicked = null) => Show(title, body, null, null, clicked);

    public void Show(string title, string body, string route, Action? clicked) => Show(title, body, null, route, clicked);

    public void Show(string title, string body, NotificationSource? source, string? route, Action? clicked)
    {
        try
        {
            if (_context.GetSystemService(Context.NotificationService) is not NotificationManager manager)
            {
                return;
            }

            var channel = CreateChannel(manager, source);
            var id = Interlocked.Increment(ref _nextId);
            if (clicked is not null)
            {
                Pending[id] = clicked;
            }

            var intent = new Intent(_context, typeof(MainActivity));
            intent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            intent.PutExtra(ActionExtra, id);
            if (route is not null)
            {
                intent.PutExtra(RouteExtra, route);
            }

            var pending = PendingIntent.GetActivity(_context, id, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
#pragma warning disable CA1422 // The builder without a channel serves Android 7 and older only.
            var builder = Build.VERSION.SdkInt >= BuildVersionCodes.O ? new Notification.Builder(_context, channel) : new Notification.Builder(_context);
#pragma warning restore CA1422
            builder.SetSmallIcon(Resource.Drawable.ic_envelope)
                .SetContentTitle(title)
                .SetContentText(body)
                .SetStyle(new Notification.BigTextStyle().BigText(body))
                .SetCategory(Notification.CategoryEmail)
                .SetAutoCancel(true)
                .SetContentIntent(pending);
            manager.Notify(route is null ? null : MailTag, id, builder.Build());
        }
#pragma warning disable CA1031 // Best effort by contract.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Makes the channel of <paramref name="source"/> (or keeps it as its user set it) and returns its identifier.</summary>
    private string CreateChannel(NotificationManager manager, NotificationSource? source)
    {
        var id = source is null ? ChannelId : AccountChannelPrefix + source.Account.Value.ToString("N");
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            manager.DeleteNotificationChannel(FormerChannelId);
            manager.CreateNotificationChannel(new NotificationChannel(id, source?.Name ?? _channelName(), NotificationImportance.High));
        }

        return id;
    }

    public bool HasSystemSettings => Build.VERSION.SdkInt >= BuildVersionCodes.O;

    /// <summary>The page of the phone's settings for the channel of <paramref name="source"/>: sound, vibration, banner, lock screen.</summary>
    public bool OpenSystemSettings(NotificationSource? source)
    {
        try
        {
            if (_context.GetSystemService(Context.NotificationService) is not NotificationManager manager)
            {
                return false;
            }

            var intent = new Intent(global::Android.Provider.Settings.ActionChannelNotificationSettings);
            intent.PutExtra(global::Android.Provider.Settings.ExtraAppPackage, _context.PackageName);
            intent.PutExtra(global::Android.Provider.Settings.ExtraChannelId, CreateChannel(manager, source));
            intent.AddFlags(ActivityFlags.NewTask);
            _context.StartActivity(intent);
            return true;
        }
#pragma warning disable CA1031 // A phone without that page: the settings say that it did not open.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    /// <summary>The channels of the accounts removed, or that share the settings of all accounts again, leave the settings of the phone.</summary>
    public void KeepSources(IReadOnlyCollection<AccountId> accounts)
    {
        try
        {
            if (Build.VERSION.SdkInt < BuildVersionCodes.O
                || _context.GetSystemService(Context.NotificationService) is not NotificationManager manager)
            {
                return;
            }

            var kept = accounts.Select(a => AccountChannelPrefix + a.Value.ToString("N")).ToHashSet(StringComparer.Ordinal);
            var gone = (manager.NotificationChannels ?? []).Select(c => c.Id).OfType<string>()
                .Where(id => id.StartsWith(AccountChannelPrefix, StringComparison.Ordinal) && !kept.Contains(id));
            foreach (var id in gone.ToList())
            {
                manager.DeleteNotificationChannel(id);
            }
        }
#pragma warning disable CA1031 // Best effort by contract.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// Shirmail is on screen: the notifications of messages have done their work, those of mail read since included.
    /// The reminders stay until they are pressed or swiped away.
    /// </summary>
    public static void RemoveSeen(Context context)
    {
        try
        {
            if (context.GetSystemService(Context.NotificationService) is NotificationManager manager)
            {
                foreach (var shown in (manager.GetActiveNotifications() ?? []).Where(n => n.Tag == MailTag))
                {
                    manager.Cancel(MailTag, shown.Id);
                    Pending.TryRemove(shown.Id, out _);
                }
            }
        }
#pragma warning disable CA1031 // Best effort: they can still be swiped away.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// Shirmail was opened by a notification. What it names is opened by the application as it is now (started
    /// again since, perhaps: Android stops an application it no longer shows); a notification that names nothing
    /// runs the action given with it, which only the process that showed it still has.
    /// </summary>
    public static void HandleIntent(Intent? intent)
    {
        if (intent is null || !intent.HasExtra(ActionExtra))
        {
            return;
        }

        var id = intent.GetIntExtra(ActionExtra, 0);
        var route = intent.GetStringExtra(RouteExtra);
        intent.RemoveExtra(ActionExtra);
        intent.RemoveExtra(RouteExtra);
        Pending.TryRemove(id, out var action);
        if (route is not null)
        {
            AndroidComposition.OpenRouteWhenReady(route);
        }
        else if (action is not null)
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}

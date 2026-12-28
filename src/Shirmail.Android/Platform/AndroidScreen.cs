// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content;
using Android.OS;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;

namespace Shirmail.Android.Platform;

/// <summary>Tells the mail whether the screen of the phone is on, for as long as the process lives.</summary>
internal sealed class AndroidScreen : BroadcastReceiver
{
    /// <summary>A screen lit for a shorter time (a glance at the clock) does not open the connections again.</summary>
    private static readonly TimeSpan Glance = TimeSpan.FromSeconds(5);

    private readonly PowerManager? _power;
    private readonly MailPace _pace;

    private AndroidScreen(PowerManager? power, MailPace pace)
    {
        _power = power;
        _pace = pace;
    }

    public static void Follow(Context context, MailPace pace)
    {
        var power = context.GetSystemService(Context.PowerService) as PowerManager;
        var screen = new AndroidScreen(power, pace);
        pace.IsScreenOn = screen.IsOn;
        var changes = new IntentFilter(Intent.ActionScreenOn);
        changes.AddAction(Intent.ActionScreenOff);
        context.RegisterReceiver(screen, changes);
    }

    private bool IsOn => _power?.IsInteractive ?? true;

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (intent?.Action == Intent.ActionScreenOff)
        {
            _pace.IsScreenOn = false;
        }
        else if (!_pace.IsScreenOn)
        {
            UiTasks.Observe(LitAsync());
        }
    }

    private async Task LitAsync()
    {
        await Task.Delay(Glance);
        if (IsOn)
        {
            _pace.IsScreenOn = true;
        }
    }
}

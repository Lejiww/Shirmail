// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.App;
using Android.Content;

namespace Shirmail.Android.Platform;

/// <summary>Shirmail listens for mail again after the phone restarted or Shirmail was updated, without being opened.</summary>
[BroadcastReceiver(Name = "io.github.lejiww.shirmail.MailWatchStarter", Enabled = true, Exported = false)]
[IntentFilter([Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced])]
public sealed class MailWatchStarter : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is not null && intent?.Action is Intent.ActionBootCompleted or Intent.ActionMyPackageReplaced)
        {
            MailWatchService.Start(context);
        }
    }
}

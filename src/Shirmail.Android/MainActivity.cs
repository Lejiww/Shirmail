// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;
using Shirmail.Android.Platform;

namespace Shirmail.Android;

[Activity(
    Label = "Shirmail",
    Theme = "@style/ShirmailTheme",
    Icon = "@mipmap/icon",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    WindowSoftInputMode = global::Android.Views.SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
[IntentFilter(
    [Intent.ActionView],
    Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = CustomTabBrowser.ReturnScheme,
    DataHost = CustomTabBrowser.ReturnHost)]
public sealed class MainActivity : AvaloniaMainActivity
{
    /// <summary>The activity on screen: web views and the sign-in tab start from it.</summary>
    internal static MainActivity? Current { get; private set; }

    private const int NotificationsRequest = 1;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        Shirmail.Desktop.Services.TextClipboards.Platform = _ => new AndroidTextClipboard(this);
        base.OnCreate(savedInstanceState);
        AndroidNotifier.HandleIntent(Intent);
        // New mail is heard while the phone sleeps: Shirmail stays alive behind a quiet notification.
        MailWatchService.Start(this);

        // Android 13 and later show no notification (new mail, reminders) until the user allows them: the system
        // asks once, and does not ask again after a refusal (the choice then stays in the phone's settings).
        if (OperatingSystem.IsAndroidVersionAtLeast(33)
            && CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            RequestPermissions([global::Android.Manifest.Permission.PostNotifications], NotificationsRequest);
        }
        else
        {
            AskBatteryExemption();
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == NotificationsRequest)
        {
            AskBatteryExemption();
        }
    }

    /// <summary>
    /// Once: asks Android to leave Shirmail out of its battery optimization, without which the phone, idle, lets the
    /// checks run only every few minutes at best (the choice stays in the phone's settings afterwards).
    /// </summary>
    private void AskBatteryExemption()
    {
        const string Asked = "battery.exemption.asked";
        var settings = GetSharedPreferences("shirmail", FileCreationMode.Private);
        if (settings is null || settings.GetBoolean(Asked, false)
            || GetSystemService(PowerService) is not PowerManager power || PackageName is not { } package
            || power.IsIgnoringBatteryOptimizations(package))
        {
            return;
        }

        settings.Edit()?.PutBoolean(Asked, true)?.Apply();
        try
        {
#pragma warning disable CA1416 // Android 6 and later, below the minimum version of the application.
            StartActivity(new Intent(global::Android.Provider.Settings.ActionRequestIgnoreBatteryOptimizations)
                .SetData(global::Android.Net.Uri.Parse("package:" + package)));
#pragma warning restore CA1416
        }
        catch (ActivityNotFoundException)
        {
            // A phone without this screen: the checks run as Android allows.
        }
    }

    // Out of sight, new mail is notified again (in sight, the list shows it).
    protected override void OnResume()
    {
        base.OnResume();
        if (AndroidComposition.Shell is { } shell)
        {
            shell.IsWindowActive = true;
        }
    }

    protected override void OnPause()
    {
        if (AndroidComposition.Shell is { } shell)
        {
            shell.IsWindowActive = false;
        }

        base.OnPause();
    }

    protected override void OnDestroy()
    {
        if (Current == this)
        {
            Current = null;
        }

        base.OnDestroy();
    }

    /// <summary>
    /// Keys of a physical keyboard go to the page being written in (formatted text) when it has the focus:
    /// Avalonia's view would take them all otherwise. Back stays with the application.
    /// </summary>
    public override bool DispatchKeyEvent(global::Android.Views.KeyEvent? e)
    {
        if (e is not null && e.KeyCode != global::Android.Views.Keycode.Back && CurrentFocus is global::Android.Webkit.WebView page)
        {
            return page.DispatchKeyEvent(e);
        }

        return base.DispatchKeyEvent(e);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        AndroidNotifier.HandleIntent(intent);
    }
}

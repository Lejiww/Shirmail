// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;
using Shirmail.Android.Platform;
using Shirmail.Desktop.Services;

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

    /// <summary>The questions of the system being asked, by number: the answer goes to the activity on screen then.</summary>
    private static readonly Dictionary<int, TaskCompletionSource<IReadOnlyDictionary<string, bool>>> Questions = [];
    private static readonly SemaphoreSlim OneQuestion = new(1, 1);
    private static int _lastQuestion;

    private SmoothTouch? _smoothTouch;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        Shirmail.Desktop.Services.TextClipboards.Platform = _ => new AndroidTextClipboard(this);
        base.OnCreate(savedInstanceState);
        AndroidNotifier.HandleIntent(Intent);
        // New mail is heard while the phone sleeps: Shirmail stays alive behind a quiet notification.
        MailWatchService.Start(this);

        UiTasks.Observe(AskAtStartAsync());
    }

    /// <summary>
    /// The questions of the first start, one after the other. Notifications: Android 13 and later show none (new mail,
    /// reminders) until the user allows them; the system asks no more after a refusal. Contacts: asked once by Shirmail,
    /// whatever the answer. Every choice can be changed in Settings, Permissions.
    /// </summary>
    private async Task AskAtStartAsync()
    {
        const string ContactsAsked = "contacts.asked";
        var settings = GetSharedPreferences("shirmail", FileCreationMode.Private);
        var wanted = new List<string>();
        if (OperatingSystem.IsAndroidVersionAtLeast(33)
            && CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            wanted.Add(global::Android.Manifest.Permission.PostNotifications);
        }

        if (AndroidComposition.Startup?.Preferences.Current.DeviceContactNames == true
            && settings?.GetBoolean(ContactsAsked, false) == false
            && CheckSelfPermission(global::Android.Manifest.Permission.ReadContacts) != Permission.Granted)
        {
            wanted.Add(global::Android.Manifest.Permission.ReadContacts);
        }

        if (wanted.Count > 0)
        {
            var answers = await AskAsync([.. wanted]);
            // No answer (Shirmail left while the question was shown): asked again at the next start.
            if (answers.ContainsKey(global::Android.Manifest.Permission.ReadContacts))
            {
                settings?.Edit()?.PutBoolean(ContactsAsked, true)?.Apply();
            }
        }

        AskBatteryExemption();
    }

    /// <summary>
    /// Shows the questions of the system for <paramref name="permissions"/>; the answers given, by permission (empty when
    /// the question was interrupted). One set at a time, as Android requires.
    /// </summary>
    internal async Task<IReadOnlyDictionary<string, bool>> AskAsync(string[] permissions)
    {
        await OneQuestion.WaitAsync();
        try
        {
            var question = ++_lastQuestion;
            var answer = new TaskCompletionSource<IReadOnlyDictionary<string, bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
            Questions[question] = answer;
            RequestPermissions(permissions, question);
            return await answer.Task;
        }
        finally
        {
            OneQuestion.Release();
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        AndroidComposition.Permissions?.ReadAgain();
        if (Questions.Remove(requestCode, out var answer))
        {
            answer.TrySetResult(permissions.Zip(grantResults).ToDictionary(p => p.First, p => p.Second == Permission.Granted, StringComparer.Ordinal));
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

    // Out of sight, new mail is notified again (in sight, the list shows it). Back on screen, perhaps from the settings
    // of the phone: what was allowed or taken back there takes effect at once.
    protected override void OnResume()
    {
        base.OnResume();
        AndroidNotifier.RemoveSeen(this);
        AndroidComposition.Permissions?.ReadAgain();
        if (AndroidComposition.Shell is { } shell)
        {
            shell.IsWindowActive = true;
        }
    }

    public override bool DispatchTouchEvent(global::Android.Views.MotionEvent? ev)
    {
        (_smoothTouch ??= new SmoothTouch(this)).OnTouch(ev);
        return base.DispatchTouchEvent(ev);
    }

    protected override void OnPause()
    {
        _smoothTouch?.Stop();
        if (AndroidComposition.Shell is { } shell)
        {
            shell.IsWindowActive = false;
        }

        // What was asked for on screen (a reminder, a message to send later, another interval) counts from now on.
        MailWatchService.Start(this);
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        if (Current == this)
        {
            Current = null;
        }

        _smoothTouch?.Dispose();
        _smoothTouch = null;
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

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Shirmail.Application.Preferences;
using Settings = Android.Provider.Settings;

namespace Shirmail.Android.Platform;

/// <summary>
/// The permissions Android keeps for Shirmail. Two are questions of the system (contacts, notifications), the others
/// each have a page of the settings of the phone. Android tells an application nothing of what the user changes there:
/// everything is read again when Shirmail comes back on screen (<see cref="ReadAgain"/>).
/// </summary>
internal sealed class AndroidPermissions : IDevicePermissions
{
    /// <summary>The page of an application where its battery use is set (Android names it, without a constant for it).</summary>
    private const string BatteryPage = "android.settings.VIEW_ADVANCED_POWER_USAGE_DETAIL";
    private const string ExactAlarmOperation = "android:schedule_exact_alarm";

    /// <summary>An answer that comes sooner was not given by the user: Android asks no more, and refuses by itself.</summary>
    private static readonly TimeSpan Unasked = TimeSpan.FromSeconds(1);

    private readonly Context _context;
    private readonly Func<MainActivity?> _activity;
    private readonly Lock _gate = new();
    private readonly Dictionary<DevicePermission, DevicePermissionState> _known = [];

    public AndroidPermissions(Context context, Func<MainActivity?> activity)
    {
        _context = context;
        _activity = activity;
        Offered = [.. Enum.GetValues<DevicePermission>().Where(p => p != DevicePermission.ExactAlarms || HasExactAlarmChoice)];
        foreach (var permission in Offered)
        {
            _known[permission] = StateOf(permission);
        }
    }

    public IReadOnlyList<DevicePermission> Offered { get; }

    public event EventHandler<DevicePermission>? Changed;

    public DevicePermissionState StateOf(DevicePermission permission) => permission switch
    {
        DevicePermission.Contacts => State(Has(global::Android.Manifest.Permission.ReadContacts)),
        DevicePermission.Notifications => State(_context.GetSystemService(Context.NotificationService) is NotificationManager manager && manager.AreNotificationsEnabled()),
        DevicePermission.Background => State(IsOutOfBatteryOptimization),
        DevicePermission.ExactAlarms => ExactAlarms(),
        _ => State(_context.PackageManager?.CanRequestPackageInstalls() == true),
    };

    /// <summary>Says what changed since the last reading.</summary>
    public void ReadAgain()
    {
        var changed = new List<DevicePermission>();
        lock (_gate)
        {
            foreach (var permission in Offered)
            {
                var state = StateOf(permission);
                if (_known[permission] != state)
                {
                    _known[permission] = state;
                    changed.Add(permission);
                }
            }
        }

        foreach (var permission in changed)
        {
            Changed?.Invoke(this, permission);
        }
    }

    public Task<bool> RequestAsync(DevicePermission permission, CancellationToken cancellationToken) => permission switch
    {
        DevicePermission.Contacts => AskAsync(global::Android.Manifest.Permission.ReadContacts, permission, cancellationToken),
        // Allowed as a permission but turned off on its page, or an Android that asks nothing: the page.
        DevicePermission.Notifications when OperatingSystem.IsAndroidVersionAtLeast(33) && !Has(global::Android.Manifest.Permission.PostNotifications) =>
            AskAsync(global::Android.Manifest.Permission.PostNotifications, permission, cancellationToken),
        DevicePermission.Background => Task.FromResult(Open(Settings.ActionRequestIgnoreBatteryOptimizations) || OpenSettings(permission)),
        _ => Task.FromResult(OpenSettings(permission)),
    };

    public bool OpenSettings(DevicePermission permission) => permission switch
    {
        DevicePermission.Notifications => OpenNotifications() || OpenDetails(),
        DevicePermission.Background => Open(BatteryPage) || Open(Settings.ActionIgnoreBatteryOptimizationSettings, forShirmail: false) || OpenDetails(),
        DevicePermission.ExactAlarms when OperatingSystem.IsAndroidVersionAtLeast(31) => Open(Settings.ActionRequestScheduleExactAlarm) || OpenDetails(),
        DevicePermission.InstallUpdates => Open(Settings.ActionManageUnknownAppSources) || OpenDetails(),
        _ => OpenDetails(),
    };

    private static DevicePermissionState State(bool granted) => granted ? DevicePermissionState.Granted : DevicePermissionState.Refused;

    private bool Has(string permission) => _context.CheckSelfPermission(permission) == Permission.Granted;

    private bool IsOutOfBatteryOptimization =>
        _context.GetSystemService(Context.PowerService) is PowerManager power && power.IsIgnoringBatteryOptimizations(_context.PackageName);

    /// <summary>Before Android 12 nothing is asked for exact alarms; from Android 13 on, a calendar has them at installation.</summary>
    [System.Runtime.Versioning.SupportedOSPlatformGuard("android31.0")]
    private static bool HasExactAlarmChoice => OperatingSystem.IsAndroidVersionAtLeast(31) && !OperatingSystem.IsAndroidVersionAtLeast(33);

    /// <summary>An application left out of the battery optimization may also set exact alarms, whatever its own switch says.</summary>
    private DevicePermissionState ExactAlarms()
    {
        if (!HasExactAlarmChoice)
        {
            return DevicePermissionState.Granted;
        }

        if (_context.GetSystemService(Context.AlarmService) is not AlarmManager alarms || !alarms.CanScheduleExactAlarms())
        {
            return DevicePermissionState.Refused;
        }

        return IsOutOfBatteryOptimization && !HasExactAlarmSwitch() ? DevicePermissionState.Included : DevicePermissionState.Granted;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android31.0")]
    private bool HasExactAlarmSwitch()
    {
        if (_context.GetSystemService(Context.AppOpsService) is not AppOpsManager operations || _context.PackageName is not { } package)
        {
            return true;
        }

#pragma warning disable CA1422 // Renamed by Android 16, which keeps this name working.
        var mode = operations.UnsafeCheckOpNoThrow(ExactAlarmOperation, global::Android.OS.Process.MyUid(), package);
#pragma warning restore CA1422
        return mode is AppOpsManagerMode.Allowed or AppOpsManagerMode.Default;
    }

    private async Task<bool> AskAsync(string name, DevicePermission permission, CancellationToken cancellationToken)
    {
        if (_activity() is not { } activity)
        {
            return OpenSettings(permission);
        }

        var before = activity.ShouldShowRequestPermissionRationale(name);
        var asked = Stopwatch.GetTimestamp();
        await activity.AskAsync([name]).WaitAsync(cancellationToken);
        return Has(name) || before || activity.ShouldShowRequestPermissionRationale(name) || Stopwatch.GetElapsedTime(asked) > Unasked
            || OpenSettings(permission);
    }

    private bool OpenNotifications()
    {
        var page = new Intent(Settings.ActionAppNotificationSettings);
        page.PutExtra(Settings.ExtraAppPackage, _context.PackageName);
        return Start(page);
    }

    private bool OpenDetails() => Open(Settings.ActionApplicationDetailsSettings);

    private bool Open(string action, bool forShirmail = true)
    {
        var page = new Intent(action);
        if (forShirmail)
        {
            page.SetData(global::Android.Net.Uri.Parse("package:" + _context.PackageName));
        }

        return Start(page);
    }

    private bool Start(Intent page)
    {
        try
        {
            if (_activity() is { } activity)
            {
                activity.StartActivity(page);
            }
            else
            {
                _context.StartActivity(page.AddFlags(ActivityFlags.NewTask));
            }

            return true;
        }
        catch (Exception exception) when (exception is ActivityNotFoundException or Java.Lang.SecurityException)
        {
            // A phone without this page: the next one is tried.
            return false;
        }
    }
}

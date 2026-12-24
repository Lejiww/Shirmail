// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// A permission in the settings: what it is for, whether Shirmail has it, and the switch that gives it or takes it back.
/// The switch always shows what the phone says, whatever was asked.
/// </summary>
public sealed partial class PermissionItemViewModel : ObservableObject
{
    private readonly Localizer _localizer;
    private readonly Func<PermissionItemViewModel, bool, Task> _change;
    private readonly Action<PermissionItemViewModel> _openSettings;
    private bool _reading;

    internal PermissionItemViewModel(
        DevicePermission permission,
        IconKind icon,
        Localizer localizer,
        Func<PermissionItemViewModel, bool, Task> change,
        Action<PermissionItemViewModel> openSettings)
    {
        Permission = permission;
        Icon = icon;
        _localizer = localizer;
        _change = change;
        _openSettings = openSettings;
    }

    public DevicePermission Permission { get; }

    public IconKind Icon { get; }

    public string Title => _localizer[$"settings.permissions.{Permission}.title"];

    public string Text => _localizer[$"settings.permissions.{Permission}.text"];

    /// <summary>Allowed by the phone and used by Shirmail.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(AccessibleName))]
    public partial bool IsOn { get; set; }

    /// <summary>Another permission gives it: there is nothing to change here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange), nameof(Note), nameof(HasNote))]
    public partial bool IsIncluded { get; private set; }

    /// <summary>Shirmail no longer uses it, but the phone still allows it: a link leads to where it is taken back there too.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note), nameof(HasNote))]
    public partial bool IsKeptByPhone { get; private set; }

    public bool CanChange => !IsIncluded;

    public string StateText => _localizer[IsOn ? "settings.permissions.on" : "settings.permissions.off"];

    public string AccessibleName => DisplayText.List(_localizer, Title, StateText);

    public string Note =>
        IsKeptByPhone ? _localizer["settings.permissions.kept"]
        : IsIncluded ? _localizer.Format("settings.permissions.included", ("permission", _localizer[$"settings.permissions.{DevicePermission.Background}.title"]))
        : string.Empty;

    public bool HasNote => Note.Length > 0;

    [RelayCommand]
    private void OpenSettings() => _openSettings(this);

    /// <summary>Shows what the phone says now, without asking anything.</summary>
    internal void Show(DevicePermissionState state, bool isUsed)
    {
        _reading = true;
        IsIncluded = state == DevicePermissionState.Included;
        IsKeptByPhone = state == DevicePermissionState.Granted && !isUsed;
        IsOn = state != DevicePermissionState.Refused && isUsed;
        _reading = false;
    }

    internal void RefreshTexts() => OnPropertyChanged(string.Empty);

    partial void OnIsOnChanged(bool value)
    {
        if (!_reading)
        {
            UiTasks.Observe(_change(this, value));
        }
    }
}

/// <summary>What the system gives every application when it is installed, for the user to know: no switch exists.</summary>
public sealed class InstallPermissionItem(string key, IconKind icon, Localizer localizer) : ObservableObject
{
    public IconKind Icon { get; } = icon;

    public string Title => localizer[$"settings.permissions.{key}.title"];

    public string Text => localizer[$"settings.permissions.{key}.text"];

    internal void RefreshTexts() => OnPropertyChanged(string.Empty);
}

/// <summary>Settings → Permissions: everything Shirmail asks the phone for, with its state, given or taken back one by one.</summary>
public sealed partial class SettingsViewModel
{
    private readonly IDevicePermissions? _permissions;

    /// <summary>The permissions of the phone; null on a computer, which has none: no section.</summary>
    public IDevicePermissions? Permissions
    {
        get => _permissions;
        init
        {
            _permissions = value;
            if (value is null)
            {
                return;
            }

            PermissionItems = [.. value.Offered.Select(p => new PermissionItemViewModel(p, IconOf(p), _localizer, ChangePermissionAsync, OpenPermissionSettings))];
            InstallPermissions =
            [
                new("install.network", IconKind.Server, _localizer),
                new("install.start", IconKind.Refresh, _localizer),
                new("install.service", IconKind.Clock, _localizer),
                // A choice for some versions of Android only.
                .. value.Offered.Contains(DevicePermission.ExactAlarms)
                    ? Array.Empty<InstallPermissionItem>()
                    : [new(nameof(DevicePermission.ExactAlarms), IconOf(DevicePermission.ExactAlarms), _localizer)],
            ];
            string[] searched = ["settings.permissions.granted", .. value.Offered.Select(p => $"settings.permissions.{p}.title")];
            var at = Sections.Select((s, i) => (s, i)).First(x => x.s.Section == SettingsSection.Notifications).i + 1;
            Sections = [.. Sections.Take(at), new(SettingsSection.Permissions, IconKind.Lock, _localizer, searched), .. Sections.Skip(at)];
            RefreshPermissions();
            value.Changed += OnPermissionChanged;
        }
    }

    public bool IsPermissions => Is(SettingsSection.Permissions);

    public IReadOnlyList<PermissionItemViewModel> PermissionItems { get; private init; } = [];

    public IReadOnlyList<InstallPermissionItem> InstallPermissions { get; private init; } = [];

    /// <summary>The phone could open neither its question nor its page: where to go by hand (empty: nothing to say).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPermissionProblem))]
    public partial string PermissionProblem { get; private set; } = string.Empty;

    public bool HasPermissionProblem => PermissionProblem.Length > 0;

    private static IconKind IconOf(DevicePermission permission) => permission switch
    {
        DevicePermission.Contacts => IconKind.Contact,
        DevicePermission.Notifications => IconKind.Bell,
        DevicePermission.Background => IconKind.Bolt,
        DevicePermission.ExactAlarms => IconKind.Clock,
        _ => IconKind.Download,
    };

    private void OnPermissionChanged(object? sender, DevicePermission permission) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(RefreshPermissions);

    /// <summary>Reads every permission again: one may come with another.</summary>
    private void RefreshPermissions()
    {
        if (_permissions is not { } permissions)
        {
            return;
        }

        foreach (var item in PermissionItems)
        {
            item.Show(permissions.StateOf(item.Permission), item.Permission != DevicePermission.Contacts || Preferences.DeviceContactNames);
        }
    }

    /// <summary>
    /// Given: the phone asks its question, or shows its page. Taken back: Shirmail stops reading the contacts at once,
    /// by itself; the others are held by the phone, whose page opens on the switch to turn off.
    /// </summary>
    private async Task ChangePermissionAsync(PermissionItemViewModel item, bool wanted)
    {
        if (_permissions is not { } permissions)
        {
            return;
        }

        PermissionProblem = string.Empty;
        var shown = true;
        if (item.Permission == DevicePermission.Contacts)
        {
            Update(p => p with { DeviceContactNames = wanted });
            if (wanted && permissions.StateOf(item.Permission) == DevicePermissionState.Refused)
            {
                shown = await permissions.RequestAsync(item.Permission, CancellationToken.None);
            }
        }
        else
        {
            shown = wanted ? await permissions.RequestAsync(item.Permission, CancellationToken.None) : permissions.OpenSettings(item.Permission);
        }

        ShowPermissionProblem(shown);
        // The switch goes back to what is true until the user has answered: the answer moves it.
        Avalonia.Threading.Dispatcher.UIThread.Post(RefreshPermissions);
    }

    private void OpenPermissionSettings(PermissionItemViewModel item) =>
        ShowPermissionProblem(_permissions?.OpenSettings(item.Permission) == true);

    private void ShowPermissionProblem(bool shown) =>
        PermissionProblem = shown ? string.Empty : _localizer["settings.permissions.failed"];

    private void RefreshPermissionTexts()
    {
        foreach (var item in PermissionItems)
        {
            item.RefreshTexts();
        }

        foreach (var item in InstallPermissions)
        {
            item.RefreshTexts();
        }
    }

    private void StopPermissions()
    {
        if (_permissions is { } permissions)
        {
            permissions.Changed -= OnPermissionChanged;
        }
    }
}

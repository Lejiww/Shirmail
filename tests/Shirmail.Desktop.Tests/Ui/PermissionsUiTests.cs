// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Settings → Permissions on a phone: what is allowed is shown, given or taken back one by one, with effect at once.</summary>
public sealed class PermissionsUiTests
{
    private const string Saved = "Plumber";

    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, SettingsViewModel Settings) Open(TestPermissions? permissions, TestDeviceContacts? contacts = null, AppTheme theme = AppTheme.Light)
    {
        var harness = new UiHarness(theme: theme, deviceContacts: contacts) { Permissions = permissions };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsAsync(permissions is null ? SettingsSection.General : SettingsSection.Permissions));
        return (harness, shell, window, Assert.IsType<SettingsViewModel>(shell.OpenedSettings));
    }

    private static PermissionItemViewModel Item(SettingsViewModel settings, DevicePermission permission) => settings.PermissionItems.First(p => p.Permission == permission);

    [AvaloniaFact]
    public void A_computer_has_no_such_section()
    {
        var (harness, _, window, settings) = Open(null);
        using var _ = harness;
        Assert.DoesNotContain(settings.Sections, s => s.Section == SettingsSection.Permissions);
        Assert.Empty(settings.PermissionItems);
        // The marks of a list that opens pages, as on a phone, are not shown next to the page they would open.
        Assert.DoesNotContain(UiHarness.Find<ListBox>(window, "SettingsSections").GetVisualDescendantsOfType<TextBlock>(), t => t.Classes.Contains("sectionChevron") && t.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Each_permission_of_the_phone_is_listed_with_its_state(AppTheme theme)
    {
        var permissions = new TestPermissions
        {
            [DevicePermission.Contacts] = DevicePermissionState.Granted,
            [DevicePermission.Background] = DevicePermissionState.Granted,
            [DevicePermission.ExactAlarms] = DevicePermissionState.Included,
        };
        var (harness, _, window, settings) = Open(permissions, theme: theme);
        using var _ = harness;

        Assert.Equal(permissions.Offered, settings.PermissionItems.Select(p => p.Permission));
        Assert.Equal([true, false, true, true, false], settings.PermissionItems.Select(p => p.IsOn));
        Assert.Equal(["Allowed", "Not allowed", "Allowed", "Allowed", "Not allowed"], settings.PermissionItems.Select(p => p.StateText));
        var alarms = Item(settings, DevicePermission.ExactAlarms);
        Assert.False(alarms.CanChange);
        Assert.Contains("Background activity", alarms.Note, StringComparison.Ordinal);
        Assert.Equal(3, settings.InstallPermissions.Count);
        Assert.True(UiHarness.Find<StackPanel>(window, "PermissionsPage").IsEffectivelyVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-permissions-{theme.ToString().ToLowerInvariant()}");
        // Nothing is asked by showing the page.
        Assert.Empty(permissions.Asked);
        Assert.Empty(permissions.Opened);
        window.Close();
    }

    [AvaloniaFact]
    public void Exact_alarms_without_a_choice_are_told_with_what_is_given_at_installation()
    {
        var permissions = new TestPermissions { Offered = [.. Enum.GetValues<DevicePermission>().Where(p => p != DevicePermission.ExactAlarms)] };
        var (harness, _, window, settings) = Open(permissions);
        using var _ = harness;

        Assert.DoesNotContain(settings.PermissionItems, p => p.Permission == DevicePermission.ExactAlarms);
        Assert.Equal(["Internet", "Starting with the phone", "Running in the background", "Exact alarms"], settings.InstallPermissions.Select(p => p.Title));
        window.Close();
    }

    [AvaloniaFact]
    public void Given_a_permission_is_shown_at_once_and_refused_its_switch_goes_back()
    {
        var permissions = new TestPermissions { Answer = DevicePermissionState.Granted };
        var (harness, _, window, settings) = Open(permissions);
        using var _ = harness;

        var notifications = Item(settings, DevicePermission.Notifications);
        notifications.IsOn = true;
        UiHarness.Pump();
        Assert.True(notifications.IsOn);

        permissions.Answer = DevicePermissionState.Refused;
        var background = Item(settings, DevicePermission.Background);
        background.IsOn = true;
        UiHarness.Pump();
        Assert.False(background.IsOn);
        Assert.Equal([DevicePermission.Notifications, DevicePermission.Background], permissions.Asked);
        Assert.False(settings.HasPermissionProblem);
        window.Close();
    }

    [AvaloniaFact]
    public void Taken_back_the_page_of_the_phone_opens_and_the_switch_follows_what_is_done_there()
    {
        var permissions = new TestPermissions { [DevicePermission.Notifications] = DevicePermissionState.Granted };
        var (harness, _, window, settings) = Open(permissions);
        using var _ = harness;

        var notifications = Item(settings, DevicePermission.Notifications);
        notifications.IsOn = false;
        UiHarness.Pump();
        Assert.Equal([DevicePermission.Notifications], permissions.Opened);
        // Not taken back yet: the switch says so.
        Assert.True(notifications.IsOn);

        permissions[DevicePermission.Notifications] = DevicePermissionState.Refused;
        UiHarness.Pump();
        Assert.False(notifications.IsOn);
        Assert.Empty(permissions.Asked);

        // A phone that opens nothing: the user is told where to go.
        permissions.Opens = false;
        notifications.IsOn = true;
        UiHarness.Pump();
        Assert.False(notifications.IsOn);
        Assert.True(settings.HasPermissionProblem);
        Assert.True(UiHarness.Find<TextBlock>(window, "PermissionProblem").IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Turning_the_contacts_off_forgets_their_names_at_once_and_on_shows_them_again()
    {
        var contacts = new TestDeviceContacts(new Shirmail.Application.Contacts.DeviceContact("sophie.martin@example.org", Saved));
        var permissions = new TestPermissions { [DevicePermission.Contacts] = DevicePermissionState.Granted };
        var (harness, shell, window, settings) = Open(permissions, contacts);
        using var _ = harness;
        var first = shell.Mailbox!.Messages[0];
        UiHarness.WaitUntil(() => first.Sender == Saved, "the saved name in the list");

        var item = Item(settings, DevicePermission.Contacts);
        item.IsOn = false;
        UiHarness.Pump();
        Assert.False(harness.Session.Current.DeviceContactNames);
        Assert.Empty(harness.ContactNames!.All);
        Assert.Equal("Sophie Martin", first.Sender);
        Assert.False(item.IsOn);
        // Android still allows it: said, with the way to take it back there too.
        Assert.True(item.IsKeptByPhone);
        Assert.Empty(permissions.Opened);
        item.OpenSettingsCommand.Execute(null);
        Assert.Equal([DevicePermission.Contacts], permissions.Opened);

        item.IsOn = true;
        UiHarness.WaitUntil(() => first.Sender == Saved, "the saved name again");
        Assert.True(item.IsOn);
        Assert.False(item.HasNote);
        Assert.Empty(permissions.Asked);
        window.Close();
    }

    [AvaloniaFact]
    public void Contacts_refused_then_allowed_in_the_page_name_the_messages_without_a_restart()
    {
        var contacts = new TestDeviceContacts(new Shirmail.Application.Contacts.DeviceContact("sophie.martin@example.org", Saved)) { IsAllowed = false };
        var permissions = new TestPermissions { Answer = DevicePermissionState.Granted };
        // As on the phone: the contacts hear of their permission.
        permissions.Changed += (_, permission) =>
        {
            if (permission == DevicePermission.Contacts)
            {
                contacts.IsAllowed = permissions.StateOf(permission) == DevicePermissionState.Granted;
                contacts.Raise();
            }
        };
        var (harness, shell, window, settings) = Open(permissions, contacts);
        using var _ = harness;
        var first = shell.Mailbox!.Messages[0];
        Assert.Equal("Sophie Martin", first.Sender);

        Item(settings, DevicePermission.Contacts).IsOn = true;
        UiHarness.WaitUntil(() => first.Sender == Saved, "the saved name in the list");
        Assert.Equal([DevicePermission.Contacts], permissions.Asked);
        window.Close();
    }

    [AvaloniaFact]
    public void An_update_refused_by_the_phone_goes_on_once_installing_is_allowed()
    {
        var permissions = new TestPermissions();
        using var harness = new UiHarness { Permissions = permissions };
        using var fake = new FakeUpdates(canInstall: true) { Style = Shirmail.Application.Updates.UpdateInstallStyle.SystemInstaller, InstallResult = Shirmail.Application.Updates.UpdateInstallResult.Declined };
        var updates = harness.Updates = fake.CreateViewModel(harness);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        // Allowed while nothing waits: nothing starts.
        permissions[DevicePermission.InstallUpdates] = DevicePermissionState.Granted;
        UiHarness.Pump();
        Assert.Empty(fake.Launched);
        permissions[DevicePermission.InstallUpdates] = DevicePermissionState.Refused;

        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        UiHarness.Run(() => updates.InstallCommand.ExecuteAsync(null));
        Assert.Equal(UpdateProblem.Declined, updates.Problem);
        var before = fake.Launched.Count;

        fake.InstallResult = Shirmail.Application.Updates.UpdateInstallResult.HandedOver;
        permissions[DevicePermission.InstallUpdates] = DevicePermissionState.Granted;
        UiHarness.WaitUntil(() => fake.Launched.Count == before + 1, "the installation went on");
    }

    [AvaloniaFact]
    public void The_page_follows_the_language()
    {
        var (harness, _, window, settings) = Open(new TestPermissions());
        using var _ = harness;
        settings.SelectedLanguage = settings.Languages.First(l => l.Code == "fr");
        UiHarness.Pump();
        Assert.Equal("Non autorisée", settings.PermissionItems[0].StateText);
        Assert.Equal("Autorisations", settings.Sections.First(s => s.Section == SettingsSection.Permissions).Title);
        window.Close();
    }
}

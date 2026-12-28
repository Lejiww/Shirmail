// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Settings, Notifications: on a phone, instant mail with the screen off on mobile data is the user's choice.</summary>
public sealed class InstantMailSettingUiTests
{
    [AvaloniaFact]
    public void A_phone_offers_instant_mail_on_mobile_data_and_follows_the_choice_at_once()
    {
        using var harness = new UiHarness();
        harness.Localizer.DeviceVariant = "phone";
        DeviceTraits.IsPhone = true;
        UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.AddAccountAsync("Camille", "camille@example.org"));
        var shell = harness.CreateShell();
        var window = new Window { Content = new PhoneShellView { DataContext = shell }, Width = 390, Height = 800 };
        window.Show();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Notifications));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.Pump();

        // The battery first, until the user says otherwise.
        var choice = UiHarness.Find<ToggleSwitch>(window, "InstantMailBox");
        Assert.True(choice.IsEffectivelyVisible);
        Assert.False(choice.IsChecked);

        choice.IsChecked = true;
        Assert.True(harness.Session.Current.InstantMailOnMobileData);
        Assert.True(harness.Pace.ListensOnMobileData);

        // One choice for the phone, not one per account.
        settings.SelectedNotificationScope = settings.NotificationScopes[^1];
        settings.SharesNotifications = false;
        UiHarness.Pump();
        Assert.False(UiHarness.Find<Grid>(window, "InstantMailRow").IsEffectivelyVisible);

        settings.SelectedNotificationScope = settings.NotificationScopes[0];
        UiHarness.Pump();
        Assert.True(choice.IsEffectivelyVisible);
        choice.IsChecked = false;
        Assert.False(harness.Pace.ListensOnMobileData);
        UiHarness.Run(() => settings.PendingNotificationSave);
        window.Close();
    }

    [AvaloniaFact]
    public void A_computer_has_no_such_choice()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Notifications));
        UiHarness.Pump();

        Assert.False(UiHarness.Find<Grid>(UiHarness.SettingsWindowOr(window), "InstantMailRow").IsEffectivelyVisible);
        window.Close();
    }

    [Fact]
    public void The_choice_is_kept_in_a_settings_file()
    {
        var file = SettingsBackup.Write(new UserPreferences { InstantMailOnMobileData = true });

        Assert.True(SettingsBackup.Read(file, new UserPreferences())!.InstantMailOnMobileData);
    }
}

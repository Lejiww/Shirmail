// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Updates;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>New versions of Shirmail: found, downloaded, and installed only when asked.</summary>
public sealed class UpdatesUiTests
{
    private static (ShellViewModel Shell, MainWindow Window, SettingsViewModel Settings) OpenSettings(UiHarness harness)
    {
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        return (shell, window, Assert.IsType<SettingsViewModel>(shell.OpenedSettings));
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void A_new_version_is_downloaded_then_installed_on_request(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        using var fake = new FakeUpdates(canInstall: true) { Gate = new TaskCompletionSource() };
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (shell, window, _) = OpenSettings(harness);
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";
        Assert.True(UiHarness.Find<StackPanel>(window, "UpdatesGroup").IsVisible);
        Assert.False(UiHarness.Find<Button>(window, "NavUpdate").IsVisible);

        // Found, it is downloaded at once (the preference by default) and the progress is shown.
        var check = updates.CheckCommand.ExecuteAsync(null);
        UiHarness.Run(() => Task.Delay(50));
        Assert.Equal(UpdateStage.Downloading, updates.Stage);
        Assert.True(UiHarness.Find<ProgressBar>(window, "UpdateProgress").IsVisible);
        Assert.False(UiHarness.Find<Button>(window, "UpdateInstall").IsVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-updates-downloading-{suffix}");

        fake.Gate.SetResult();
        UiHarness.Run(() => check);
        Assert.Equal(UpdateStage.Ready, updates.Stage);
        Assert.Contains("0.9.0", UiHarness.Find<TextBlock>(window, "UpdateStatus").Text, StringComparison.Ordinal);
        Assert.True(UiHarness.Find<Button>(window, "UpdateInstall").IsVisible);
        Assert.True(UiHarness.Find<Border>(window, "UpdateBanner").IsVisible);
        Assert.False(UiHarness.Find<Button>(window, "NavUpdate").IsVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-updates-ready-{suffix}");

        // Nothing was installed so far: only the button does it, and Shirmail then quits.
        Assert.Empty(fake.Launched);
        var quit = false;
        shell.QuitRequested += (_, _) => quit = true;
        updates.InstallCommand.Execute(null);
        Assert.Single(fake.Launched);
        Assert.True(quit);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_automatic_download_the_new_version_waits_for_the_button()
    {
        using var harness = new UiHarness();
        using var fake = new FakeUpdates(canInstall: true);
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (_, window, settings) = OpenSettings(harness);

        settings.UpdateAutoDownload = false;
        Assert.False(harness.Session.Current.UpdateAutoDownload);
        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.Available, updates.Stage);
        Assert.True(UiHarness.Find<Button>(window, "UpdateDownload").IsVisible);
        Assert.True(UiHarness.Find<Border>(window, "UpdateBanner").IsVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-updates-available");

        UiHarness.Run(() => updates.DownloadCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.Ready, updates.Stage);

        // An installer that does not start is said, and Shirmail stays open.
        fake.InstallResult = UpdateInstallResult.Failed;
        UiHarness.Run(() => updates.InstallCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.Failed, updates.Stage);
        Assert.Equal(UpdateProblem.Install, updates.Problem);
        window.Close();
    }

    [AvaloniaFact]
    public void A_system_package_says_a_password_is_asked_and_a_refusal_keeps_the_version_ready()
    {
        using var harness = new UiHarness();
        using var fake = new FakeUpdates(canInstall: true) { Style = UpdateInstallStyle.SystemPassword, InstallResult = UpdateInstallResult.Declined };
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (_, window, _) = OpenSettings(harness);
        var quit = false;
        updates.QuitRequested += (_, _) => quit = true;

        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.Ready, updates.Stage);
        Assert.True(UiHarness.Find<TextBlock>(window, "UpdateAuthorization").IsVisible);
        Assert.Equal(harness.Localizer["settings.updates.install.SystemPassword"], UiHarness.Find<Button>(window, "UpdateInstall").Content);

        UiHarness.Run(() => updates.InstallCommand.ExecuteAsync(null));
        Assert.False(quit);
        Assert.Equal(UpdateStage.Ready, updates.Stage);
        Assert.Equal(harness.Localizer["settings.updates.problem.Declined"], updates.StatusText);
        Assert.True(UiHarness.Find<Button>(window, "UpdateInstall").IsVisible);

        // Authorized the second time: Shirmail quits for the new version.
        fake.InstallResult = UpdateInstallResult.Quit;
        UiHarness.Run(() => updates.InstallCommand.ExecuteAsync(null));
        Assert.True(quit);
        window.Close();
    }

    [AvaloniaFact]
    public void On_a_phone_the_system_installer_takes_over_and_Shirmail_stays_open()
    {
        using var harness = new UiHarness();
        using var fake = new FakeUpdates(canInstall: true) { Style = UpdateInstallStyle.SystemInstaller, InstallResult = UpdateInstallResult.HandedOver };
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (_, window, _) = OpenSettings(harness);
        var quit = false;
        updates.QuitRequested += (_, _) => quit = true;

        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["settings.updates.install.SystemInstaller"], updates.InstallText);
        UiHarness.Run(() => updates.InstallCommand.ExecuteAsync(null));
        Assert.False(quit);
        Assert.Equal(UpdateStage.Ready, updates.Stage);
        Assert.Single(fake.Launched);
        window.Close();
    }

    [AvaloniaFact]
    public void A_copy_that_cannot_install_itself_points_to_the_download_page()
    {
        using var harness = new UiHarness();
        using var fake = new FakeUpdates(canInstall: false);
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (_, window, settings) = OpenSettings(harness);
        Assert.False(UiHarness.Find<StackPanel>(window, "UpdateAutoDownloadRow").IsVisible);

        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.Available, updates.Stage);
        Assert.False(UiHarness.Find<Button>(window, "UpdateDownload").IsVisible);
        Assert.True(UiHarness.Find<Button>(window, "UpdatePage").IsVisible);
        Uri? opened = null;
        settings.OpenWebRequested += (_, page) => opened = page;
        settings.OpenUpdatePageCommand.Execute(null);
        Assert.Equal("https://github.com/Lejiww/Shirmail/releases/tag/v0.9.0", opened?.AbsoluteUri);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-updates-manual");
        window.Close();
    }

    [AvaloniaFact]
    public void Up_to_date_and_unreachable_are_said_in_the_settings_only()
    {
        using var harness = new UiHarness();
        using var fake = new FakeUpdates(canInstall: true) { Latest = new Version(0, 1, 8) };
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (_, window, _) = OpenSettings(harness);

        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.UpToDate, updates.Stage);
        Assert.False(UiHarness.Find<Button>(window, "NavUpdate").IsVisible);
        Assert.False(UiHarness.Find<Border>(window, "UpdateBanner").IsVisible);

        fake.Offline = true;
        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.Failed, updates.Stage);
        Assert.Equal(UpdateProblem.Unreachable, updates.Problem);
        Assert.False(UiHarness.Find<Button>(window, "NavUpdate").IsVisible);
        Assert.False(UiHarness.Find<Border>(window, "UpdateBanner").IsVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-updates-unreachable");
        window.Close();
    }

    private static (ShellViewModel Shell, MainWindow Window) OpenMail(UiHarness harness)
    {
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (shell, window);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_banner_says_what_the_new_version_does_and_its_button_downloads_and_installs_it(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        using var fake = new FakeUpdates(canInstall: true);
        harness.Session.Current = harness.Session.Current with { UpdateAutoDownload = false };
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (shell, window) = OpenMail(harness);
        var banner = UiHarness.Find<Border>(window, "UpdateBanner");
        Assert.False(banner.IsVisible);

        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.True(banner.IsVisible);
        Assert.False(UiHarness.Find<Button>(window, "NavUpdate").IsVisible);
        Assert.Equal(harness.Localizer.Format("update.banner.available", ("latest", "0.9.0"), ("current", "0.1.8")), UiHarness.Find<TextBlock>(window, "UpdateBannerText").Text);
        Assert.Equal(harness.Localizer["update.banner.hint.Restart"], UiHarness.Find<TextBlock>(window, "UpdateBannerHint").Text);
        var action = UiHarness.Find<Button>(window, "UpdateBannerAction");
        Assert.Equal(harness.Localizer["update.banner.now"], action.Content);
        UiHarness.Capture(window, $"update-banner-available-{theme.ToString().ToLowerInvariant()}-{language}");

        // One press: downloaded, checked, installed; Shirmail quits for the installer.
        var quit = false;
        shell.QuitRequested += (_, _) => quit = true;
        UiHarness.Run(() => updates.UpdateNowCommand.ExecuteAsync(null));
        Assert.Single(fake.Launched);
        Assert.True(quit);
        window.Close();
    }

    [AvaloniaFact]
    public void Later_hides_the_banner_and_leaves_the_update_in_the_navigation()
    {
        using var harness = new UiHarness();
        using var fake = new FakeUpdates(canInstall: true);
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (_, window) = OpenMail(harness);

        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.Ready, updates.Stage);
        UiHarness.Pump();
        Assert.Equal(harness.Localizer["settings.updates.install.Restart"], UiHarness.Find<Button>(window, "UpdateBannerAction").Content);
        UiHarness.Capture(window, "update-banner-ready");

        updates.PutOffUpdateCommand.Execute(null);
        UiHarness.Pump();
        Assert.False(UiHarness.Find<Border>(window, "UpdateBanner").IsVisible);
        Assert.True(UiHarness.Find<Button>(window, "NavUpdate").IsVisible);
        Assert.Empty(fake.Launched);
        window.Close();
    }

    [AvaloniaFact]
    public void The_banner_shows_the_download_it_started_and_a_failure_with_a_way_to_try_again()
    {
        using var harness = new UiHarness();
        using var fake = new FakeUpdates(canInstall: true) { Gate = new TaskCompletionSource() };
        harness.Session.Current = harness.Session.Current with { UpdateAutoDownload = false };
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (_, window) = OpenMail(harness);
        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));

        var press = updates.UpdateNowCommand.ExecuteAsync(null);
        UiHarness.Run(() => Task.Delay(50));
        Assert.Equal(UpdateStage.Downloading, updates.Stage);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Border>(window, "UpdateBanner").IsVisible);
        Assert.True(UiHarness.Find<ProgressBar>(window, "UpdateBannerProgress").IsVisible);
        Assert.False(UiHarness.Find<Button>(window, "UpdateBannerAction").IsVisible);
        UiHarness.Capture(window, "update-banner-downloading");

        fake.InstallResult = UpdateInstallResult.Failed;
        fake.Gate.SetResult();
        UiHarness.Run(() => press);
        Assert.Equal(UpdateStage.Failed, updates.Stage);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Border>(window, "UpdateBanner").IsVisible);
        Assert.Equal(harness.Localizer["settings.updates.problem.Install"], UiHarness.Find<TextBlock>(window, "UpdateBannerText").Text);
        Assert.Equal(harness.Localizer["update.banner.retry"], UiHarness.Find<Button>(window, "UpdateBannerAction").Content);
        window.Close();
    }

    [AvaloniaFact]
    public void For_a_copy_updated_by_hand_the_banner_opens_the_download_page()
    {
        using var harness = new UiHarness();
        using var fake = new FakeUpdates(canInstall: false);
        var updates = harness.Updates = fake.CreateViewModel(harness);
        var (shell, window) = OpenMail(harness);
        Uri? opened = null;
        shell.OpenWebRequested += (_, page) => opened = page;

        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.Equal(harness.Localizer["update.banner.hint.Manual"], UiHarness.Find<TextBlock>(window, "UpdateBannerHint").Text);
        Assert.Equal(harness.Localizer["settings.updates.page"], UiHarness.Find<Button>(window, "UpdateBannerAction").Content);
        UiHarness.Run(() => updates.UpdateNowCommand.ExecuteAsync(null));
        Assert.Equal("https://github.com/Lejiww/Shirmail/releases/tag/v0.9.0", opened?.AbsoluteUri);
        Assert.Empty(fake.Launched);
        window.Close();
    }
}

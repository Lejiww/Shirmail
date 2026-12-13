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
        Assert.True(UiHarness.Find<Button>(window, "NavUpdate").IsVisible);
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
        Assert.True(UiHarness.Find<Button>(window, "NavUpdate").IsVisible);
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

        fake.Offline = true;
        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.Failed, updates.Stage);
        Assert.Equal(UpdateProblem.Unreachable, updates.Problem);
        Assert.False(UiHarness.Find<Button>(window, "NavUpdate").IsVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-updates-unreachable");
        window.Close();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The settings saved to a file and read back, from the General page.</summary>
public sealed class SettingsBackupUiTests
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
    public void Settings_are_saved_to_a_file_then_restored_from_it(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var (shell, window, settings) = OpenSettings(harness);
        Assert.True(UiHarness.Find<StackPanel>(window, "BackupGroup").IsVisible);

        settings.BlockTrackingPixels = false;
        UiHarness.Run(() => settings.BackupSettingsCommand.ExecuteAsync(null));
        var file = harness.Files.Saved!.ToArray();
        Assert.EndsWith(SettingsBackup.FileExtension, harness.Files.SavedName, StringComparison.Ordinal);
        Assert.DoesNotContain("helene@example.org", Encoding.UTF8.GetString(file), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(harness.Localizer["settings.backup.saved"], UiHarness.Find<TextBlock>(window, "BackupStatus").Text);
        UiHarness.Pump();
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-backup-{theme.ToString().ToLowerInvariant()}-{language}");

        // Changed since, then read back from the file: the page is opened again on the restored values.
        settings.BlockTrackingPixels = true;
        settings.CloseToTray = false;
        harness.Files.ToPick.Add(new PickedFile("settings.json", "application/json", file));
        UiHarness.Run(() => settings.RestoreSettingsCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.OpenedSettings is SettingsViewModel opened && !ReferenceEquals(opened, settings), "settings opened again");
        var restored = shell.OpenedSettings!;
        Assert.False(restored.BlockTrackingPixels);
        Assert.True(restored.CloseToTray);
        Assert.Equal(harness.Localizer["settings.backup.restored"], restored.BackupStatus);
        Assert.False(harness.Session.Current.BlockTrackingPixels);
        Assert.False(UiHarness.Run(() => harness.Store.LoadAsync(CancellationToken.None)).BlockTrackingPixels);
        window.Close();
    }

    [AvaloniaFact]
    public void A_file_that_is_not_a_settings_file_changes_nothing()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var (shell, window, settings) = OpenSettings(harness);
        var before = harness.Session.Current;

        harness.Files.ToPick.Add(new PickedFile("notes.json", "application/json", Encoding.UTF8.GetBytes("{ \"theme\": \"Dark\" }")));
        UiHarness.Run(() => settings.RestoreSettingsCommand.ExecuteAsync(null));

        Assert.Same(settings, shell.OpenedSettings);
        Assert.Same(before, harness.Session.Current);
        Assert.Equal(harness.Localizer["settings.backup.invalid"], UiHarness.Find<TextBlock>(window, "BackupStatus").Text);
        window.Close();
    }
}

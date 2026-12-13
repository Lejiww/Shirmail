// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The application settings: sections, search, settings applied at once, and the pages they lead to.</summary>
public sealed class SettingsUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Every_section_shows_its_settings(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);

        Assert.Equal(10, settings.Sections.Count);
        Assert.Equal(SettingsSection.General, settings.SelectedSection!.Section);
        foreach (var section in settings.Sections)
        {
            settings.SelectedSection = section;
            UiHarness.Run(() => Task.Delay(200)); // the page's arrival
            UiHarness.Pump();
            var page = UiHarness.Find<StackPanel>(window, $"{section.Section}Page");
            Assert.True(page.IsVisible);
            Assert.Equal(section.Title, UiHarness.Find<TextBlock>(window, "SectionTitle").Text);
            UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-{section.Section.ToString().ToLowerInvariant()}-{theme.ToString().ToLowerInvariant()}-{language}");
        }

        window.Close();
    }

    [AvaloniaFact]
    public void The_search_keeps_the_sections_that_have_the_words_and_says_when_none_has()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);

        settings.SearchText = "tracking";
        UiHarness.Pump();
        Assert.Equal([SettingsSection.Reading], settings.Sections.Where(s => s.IsMatch).Select(s => s.Section));
        Assert.Equal(SettingsSection.Reading, settings.SelectedSection!.Section);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-search");

        settings.SearchText = "TEXT size"; // capitals ignored, every word needed
        Assert.Equal([SettingsSection.Appearance], settings.Sections.Where(s => s.IsMatch).Select(s => s.Section));

        settings.SearchText = "zzz";
        UiHarness.Pump();
        Assert.True(settings.HasNoMatch);
        Assert.True(UiHarness.Find<TextBlock>(window, "SettingsNoMatch").IsVisible);

        settings.ClearSearchCommand.Execute(null);
        Assert.All(settings.Sections, s => Assert.True(s.IsMatch));
        Assert.False(settings.HasNoMatch);
        window.Close();
    }

    [AvaloniaFact]
    public void Text_size_buttons_step_reset_and_save()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        settings.Show(SettingsSection.Appearance);

        Assert.True(settings.IsDefaultTextSize);
        settings.LargerTextCommand.Execute(null);
        settings.LargerTextCommand.Execute(null);
        Assert.Equal(120, settings.TextScalePercent);
        UiHarness.Run(() => settings.PendingSave);
        Assert.Equal(1.2, harness.Store.Saved!.TextScale, 3);
        settings.ResetTextSizeCommand.Execute(null);
        Assert.True(settings.IsDefaultTextSize);
        for (var i = 0; i < 20; i++)
        {
            settings.SmallerTextCommand.Execute(null);
        }

        Assert.Equal(settings.MinTextScalePercent, settings.TextScalePercent);

        // The theme as tiles: a click applies it.
        var dark = settings.ThemeOptions.Single(o => o.Value == AppTheme.Dark);
        UiHarness.Find<ListBox>(window, "ThemeBox").SelectedItem = dark;
        UiHarness.Run(() => settings.PendingSave);
        Assert.Equal(AppTheme.Dark, harness.Store.Saved!.Theme);
        window.Close();
    }

    [AvaloniaFact]
    public void Pages_open_from_the_settings_in_the_main_window_and_the_settings_stay_in_theirs()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        Assert.True(settings.HasTemplates && settings.HasRules && settings.HasSenders && settings.HasCleanup);

        // The settings are a window of their own, and the main window stays free.
        Assert.Same(settings, Assert.Single(shell.SettingsWindows));
        Assert.Null(shell.Overlay);
        var settingsWindow = Assert.Single(window.ChildWindows.OfType<SettingsWindow>());
        Assert.True(settingsWindow.IsVisible);
        Assert.False(UiHarness.Find<Button>(UiHarness.Find<SettingsView>(settingsWindow, "SettingsWindowView"), "CloseButton").IsVisible, "the window has its own close button");

        settings.Show(SettingsSection.Writing);
        settings.OpenCommand.Execute(SettingsLink.Templates);
        UiHarness.WaitUntil(() => shell.Overlay is TemplatesViewModel, "templates shown");
        ((TemplatesViewModel)shell.Overlay!).CloseCommand.Execute(null);
        UiHarness.Pump();
        Assert.Null(shell.Overlay);
        Assert.Same(settings, shell.OpenedSettings);
        Assert.Equal(SettingsSection.Writing, settings.SelectedSection!.Section);

        settings.OpenCommand.Execute(SettingsLink.AddAccount);
        UiHarness.Pump();
        Assert.IsType<WelcomeViewModel>(shell.Overlay).LaterCommand.Execute(null);
        UiHarness.Pump();
        Assert.Same(settings, shell.OpenedSettings);

        // Asked for again, the same window comes forward on the section asked for.
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Downloads));
        Assert.Same(settings, Assert.Single(shell.SettingsWindows));
        Assert.Equal(SettingsSection.Downloads, settings.SelectedSection!.Section);

        // The signature link shows the accounts, each with its "Manage" button.
        settings.ShowSectionCommand.Execute(SettingsSection.Accounts);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "AccountsPage").IsVisible);
        Assert.Single(settings.AccountsSection!.Items);

        // Closed with its window button, the settings are gone; opened again, a new window.
        settingsWindow.Close();
        UiHarness.Pump();
        Assert.Empty(shell.SettingsWindows);
        Assert.Null(shell.OpenedSettings);
        window.Close();
    }
}

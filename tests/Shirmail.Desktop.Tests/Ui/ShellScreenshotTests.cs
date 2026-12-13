// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Renders the main window like the reference mock-up (1572×1001) and checks structure and
/// colours in both themes. Screenshots are written to artifacts/screenshots for visual review.
/// </summary>
public sealed class ShellScreenshotTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Shell_matches_reference_layout(AppTheme theme)
    {
        var harness = new UiHarness(theme: theme);
        var window = harness.ShowMainWindow();
        var frame = UiHarness.Capture(window, $"shell-empty-{theme.ToString().ToLowerInvariant()}");

        // Window bar (Ardoise design): dark across the full width, window buttons on the right.
        var header = UiHarness.Find<Border>(window, "Header");
        var headerColor = UiHarness.ResourceColor("Brush.Header");
        UiHarness.AssertColorNear(headerColor, UiHarness.PixelIn(frame, window, header, 0.003, 0.06), where: "header left");
        UiHarness.AssertColorNear(headerColor, UiHarness.PixelIn(frame, window, header, 0.997, 0.94), where: "header right");
        var nav = UiHarness.Find<Border>(window, "NavigationPane");
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Surface.Sidebar"), UiHarness.PixelIn(frame, window, nav, 0.5, 0.9), where: "sidebar");

        // Search field sits on the header, right of the navigation column.
        var search = UiHarness.Find<TextBox>(window, "SearchBox");
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Header.Search"), UiHarness.PixelIn(frame, window, search, 0.8, 0.5), tolerance: 10, where: "search");
        Assert.True(search.TranslatePoint(default, window)!.Value.X >= nav.Bounds.Width - 1);

        // Message list next to the navigation; the reading pane follows it directly, separated by a line.
        var list = UiHarness.Find<Border>(window, "MessageListPane");
        var reading = UiHarness.Find<Border>(window, "ReadingPane");
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Surface.Card"), UiHarness.PixelIn(frame, window, list, 0.02, 0.6), where: "list");
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Surface.Card"), UiHarness.PixelIn(frame, window, reading, 0.8, 0.9), where: "reading");
        Assert.Equal(list.TranslatePoint(new Avalonia.Point(list.Bounds.Width, 0), window)!.Value.X, reading.TranslatePoint(default, window)!.Value.X, 0.5);
        Assert.Equal(1, reading.BorderThickness.Left);
        // Our window buttons on Windows and Linux; macOS keeps its own (traffic lights).
        if (OperatingSystem.IsMacOS())
        {
            Assert.False(UiHarness.Find<Button>(window, "CloseButton").IsEffectivelyVisible);
        }
        else
        {
            Assert.True(UiHarness.Find<Button>(window, "CloseButton").IsEffectivelyVisible);
            Assert.Equal(UiHarness.ResourceSize("Size.Header"), UiHarness.Find<Button>(window, "MaximizeButton").Bounds.Height, 0.5);
        }

        Assert.Equal(UiHarness.ResourceSize("Width.Navigation"), nav.Bounds.Width, 0.5);
        Assert.Equal(UiHarness.ResourceSize("Size.Header"), header.Bounds.Height, 0.5);
    }

    [AvaloniaFact]
    public void Shell_texts_are_english_by_default_and_follow_the_language()
    {
        var harness = new UiHarness();
        var window = harness.ShowMainWindow();
        Assert.Equal("Shirmail", UiHarness.Find<TextBlock>(window, "AppTitle").Text);
        Assert.Equal("Search mail…", UiHarness.Find<TextBox>(window, "SearchBox").PlaceholderText);
        Assert.Equal("Maximize", UiHarness.Find<Button>(window, "MaximizeButton").GetValue(Avalonia.Automation.AutomationProperties.NameProperty));

        harness.Localizer.SetLanguage("fr");
        UiHarness.Pump();
        Assert.Equal("Shirmail", UiHarness.Find<TextBlock>(window, "AppTitle").Text);
        Assert.Equal("Agrandir", UiHarness.Find<Button>(window, "MaximizeButton").GetValue(Avalonia.Automation.AutomationProperties.NameProperty));
        UiHarness.Capture(window, "shell-empty-light-fr");
    }

    [AvaloniaFact]
    public void Menu_collapses_the_navigation()
    {
        var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);

        UiHarness.Find<Button>(window, "MenuButton").Command!.Execute(null);
        UiHarness.Pump();

        Assert.True(shell.IsNavigationCollapsed);
        Assert.Equal(UiHarness.ResourceSize("Width.Navigation.Collapsed"), UiHarness.Find<Border>(window, "NavigationPane").Bounds.Width, 0.5);
        UiHarness.Capture(window, "shell-navigation-collapsed");
    }

    [AvaloniaFact]
    public void Compose_is_disabled_without_account_and_search_is_not_a_fake_control()
    {
        var window = new UiHarness().ShowMainWindow();
        Assert.False(UiHarness.Find<Button>(window, "ComposeButton").IsEffectivelyEnabled);
        Assert.False(UiHarness.Find<TextBox>(window, "SearchBox").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public void Small_window_keeps_the_header_and_has_no_layout_crash()
    {
        var window = new UiHarness().ShowMainWindow(width: 760, height: 560);
        var frame = UiHarness.Capture(window, "shell-small-window");
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Header"), UiHarness.PixelAt(frame, 5, 5), where: "header");
    }

    [AvaloniaFact]
    public void Text_scale_enlarges_typography()
    {
        var harness = new UiHarness();
        harness.Appearance.Apply(new UserPreferences { TextScale = 1.5 });
        var window = harness.ShowMainWindow();
        Assert.Equal(14 * 1.5, UiHarness.Find<TextBlock>(window, "AppTitle").FontSize, 0.5);
        UiHarness.Capture(window, "shell-text-150");
        harness.Appearance.Apply(new UserPreferences());
    }

    [AvaloniaFact]
    public void Add_account_dialog_reports_a_real_failure_in_both_themes()
    {
        foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
        {
            var harness = new UiHarness(theme: theme, probe: new ScriptedProbe(ProbeOutcome.Success, ProbeOutcome.CertificateRejected));
            var shell = harness.CreateShell();
            var window = harness.ShowMainWindow(shell);

            shell.OpenAddAccountCommand.Execute(null);
            var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
            dialog.ToggleSettingsCommand.Execute(null);
            dialog.EmailAddress = "ada@example.org";
            dialog.UserName = "ada";
            dialog.Password = "pw";
            dialog.IncomingHost = "imap.example.org";
            dialog.OutgoingHost = "smtp.example.org";
            UiHarness.Pump();
            UiHarness.Capture(window, $"add-account-filled-{theme.ToString().ToLowerInvariant()}");

            dialog.TestConnectionCommand.Execute(null);
            UiHarness.Pump();

            Assert.Equal(ConnectionTestState.Failed, dialog.State);
            Assert.Equal("Incoming (IMAP): connected", dialog.IncomingResultText);
            Assert.Contains("certificate is not trusted", dialog.OutgoingResultText, StringComparison.Ordinal);
            Assert.True(UiHarness.Find<Border>(window, "StatusPanel").IsVisible);
            UiHarness.Capture(window, $"add-account-result-{theme.ToString().ToLowerInvariant()}");

            window.Close();
        }
    }

    [AvaloniaFact]
    public void Settings_dialog_changes_theme_and_language_live_and_saves()
    {
        var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);

        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.Pump();
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-light");

        settings.SelectedTheme = settings.ThemeOptions.Single(o => o.Value == AppTheme.Dark);
        settings.SelectedLanguage = settings.Languages.Single(l => l.Code == "fr");
        UiHarness.Pump();

        Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, Avalonia.Application.Current!.ActualThemeVariant);
        Assert.Equal("Paramètres", harness.Localizer["settings.title"]);
        UiHarness.Run(() => settings.PendingSave);
        Assert.Equal(AppTheme.Dark, harness.Store.Saved?.Theme);
        Assert.Equal("fr", harness.Store.Saved?.Language);
        Assert.Contains("Based on Shirmail, created by Lejiww", UiHarness.Find<TextBlock>(window, "Attribution").Text, StringComparison.Ordinal);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-dark-fr");

        harness.Appearance.Apply(new UserPreferences());
    }

    [AvaloniaFact]
    public void The_support_link_opens_the_donation_page_only_when_asked()
    {
        var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        var opened = new List<Uri>();
        settings.OpenWebRequested += (_, page) => opened.Add(page);
        settings.SelectedSection = settings.Sections.Last();
        UiHarness.Pump();
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-about-light");

        var sponsors = UiHarness.Find<Button>(window, "SponsorsButton");
        var liberapay = UiHarness.Find<Button>(window, "SupportButton");
        Assert.Equal("GitHub Sponsors", sponsors.Content);
        Assert.Equal("Liberapay", liberapay.Content);
        Assert.Empty(opened);

        sponsors.Command!.Execute(null);
        liberapay.Command!.Execute(null);
        Assert.Equal([new Uri("https://github.com/sponsors/Lejiww"), new Uri("https://liberapay.com/lejiww")], opened);
        window.Close();
    }
}

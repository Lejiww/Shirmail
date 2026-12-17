// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Settings → Appearance → Colours: palettes tried on the real window, applied or cancelled.</summary>
public sealed class PaletteUiTests
{
    private static string Shown(string key)
    {
        var app = Avalonia.Application.Current!;
        Assert.True(app.TryGetResource(key, app.ActualThemeVariant, out var value));
        return ThemePalettes.Hex(((ISolidColorBrush)value!).Color);
    }

    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window, SettingsViewModel Settings) Open(AppTheme theme)
    {
        var harness = new UiHarness(theme: theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.Mailbox!.SelectedMessage = shell.Mailbox.Messages[0];
        UiHarness.WaitUntil(() => shell.Mailbox.Reading.IsLoaded, "message read");
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Appearance));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.Pump();
        return (harness, shell, window, settings);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void A_palette_is_tried_on_the_window_then_cancelled_or_applied(AppTheme theme)
    {
        var (harness, shell, window, settings) = Open(theme);
        using var _ = harness;
        var dark = theme == AppTheme.Dark;
        var original = Shown("Brush.Surface.App");
        var palette = settings.Palette!;

        // Ocean, tried: the whole window shows it, nothing saved.
        palette.Selected = palette.Options.Single(o => o.Palette == ColorPalette.Ocean);
        UiHarness.Pump();
        Assert.Equal(ThemePalettes.Builtin(ColorPalette.Ocean, dark)!.Background, Shown("Brush.Surface.App"));
        Assert.True(palette.IsPending);
        Assert.Equal(ColorPalette.Original, harness.Session.Current.Palette);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-palette-ocean-{theme.ToString().ToLowerInvariant()}");

        // Another setting changed meanwhile keeps the palette tried on screen, and is kept after Cancel.
        settings.SenderPictures = !settings.SenderPictures;
        UiHarness.Pump();
        Assert.Equal(ThemePalettes.Builtin(ColorPalette.Ocean, dark)!.Background, Shown("Brush.Surface.App"));
        palette.CancelCommand.Execute(null);
        UiHarness.Pump();
        Assert.Equal(original, Shown("Brush.Surface.App"));
        Assert.Equal(settings.SenderPictures, harness.Session.Current.SenderPictures);

        // Forest, applied: saved, and still there after the settings close.
        palette.Selected = palette.Options.Single(o => o.Palette == ColorPalette.Forest);
        palette.ApplyCommand.Execute(null);
        UiHarness.Run(() => settings.PendingSave);
        Assert.Equal(ColorPalette.Forest, harness.Session.Current.Palette);

        // Plum, tried then the settings closed without applying: Forest comes back.
        palette.Selected = palette.Options.Single(o => o.Palette == ColorPalette.Plum);
        UiHarness.Pump();
        Assert.Equal(ThemePalettes.Builtin(ColorPalette.Plum, dark)!.Background, Shown("Brush.Surface.App"));
        settings.CloseCommand.Execute(null);
        UiHarness.Pump();
        Assert.Equal(ThemePalettes.Builtin(ColorPalette.Forest, dark)!.Background, Shown("Brush.Surface.App"));
        UiHarness.Capture(window, $"mailbox-palette-forest-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaFact]
    public void A_custom_palette_starts_from_the_one_in_force_says_what_reads_badly_and_applies_once_fixed()
    {
        var (harness, shell, window, settings) = Open(AppTheme.Light);
        using var _ = harness;
        var palette = settings.Palette!;
        palette.Selected = palette.Options.Single(o => o.Palette == ColorPalette.Ocean);
        palette.ApplyCommand.Execute(null);

        palette.Selected = palette.Options.Single(o => o.Palette == ColorPalette.Custom);
        UiHarness.Pump();
        Assert.Equal(ThemePalettes.Builtin(ColorPalette.Ocean, false)!.Background, palette.Rows.Single(r => r.Field == PaletteField.Background).Hex);

        // Pale text on a pale background: named, and not applied.
        palette.Rows.Single(r => r.Field == PaletteField.Text).Hex = "#E0E0E0";
        UiHarness.Pump();
        Assert.True(palette.HasProblems);
        Assert.Contains(palette.Problems, p => p.Contains("text on background", StringComparison.Ordinal));
        Assert.False(palette.CanApply);
        Assert.Equal("#E0E0E0", Shown("Brush.Text.Primary"));
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-palette-custom-problems");

        // A value that is not a colour is not taken.
        palette.Rows.Single(r => r.Field == PaletteField.Panels).Hex = "url(x)";
        Assert.False(palette.Rows.Single(r => r.Field == PaletteField.Panels).IsValid);
        palette.Rows.Single(r => r.Field == PaletteField.Panels).Hex = "#FFFFFF";

        palette.FixContrastCommand.Execute(null);
        Assert.False(palette.HasProblems);
        Assert.True(palette.CanApply);
        palette.ApplyCommand.Execute(null);
        UiHarness.Run(() => settings.PendingSave);
        Assert.Equal(ColorPalette.Custom, harness.Session.Current.Palette);
        Assert.Empty(ThemePalettes.Check(harness.Session.Current.CustomColors!.Light));
        UiHarness.Capture(window, "mailbox-palette-custom");

        // Back to Shirmail's colours.
        palette.RestoreOriginalCommand.Execute(null);
        palette.ApplyCommand.Execute(null);
        Assert.Equal(ColorPalette.Original, harness.Session.Current.Palette);
        Assert.NotNull(harness.Session.Current.CustomColors);
        window.Close();
    }
}

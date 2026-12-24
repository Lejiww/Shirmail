// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Dialogs open with one entrance and are edged with the accent, which the settings can change for the whole application.</summary>
public sealed partial class DialogEntranceUiTests
{
    /// <summary>
    /// Two animations of the same card play one after the other on screen: the dialog fades in, vanishes and
    /// fades in again. The entrance is declared once, for every dialog.
    /// </summary>
    [Fact]
    public void The_entrance_of_a_dialog_card_is_declared_once()
    {
        var desktop = Path.Combine(Localization.LocalizationTests.RepositoryRoot(), "src", "Shirmail.Desktop");
        var cards = new List<string>();
        var animated = new List<string>();
        foreach (var file in Directory.EnumerateFiles(desktop, "*.axaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            cards.AddRange(DialogCardName().Matches(text).Select(m => m.Groups["name"].Value));
            animated.AddRange(StyleBlock().Matches(text).Where(m => m.Value.Contains("<Style.Animations>", StringComparison.Ordinal))
                .Select(m => $"{Path.GetFileName(file)}: {m.Groups["selector"].Value}"));
        }

        Assert.NotEmpty(cards);
        var entrances = animated.Where(a => a.Contains("dialogCard", StringComparison.Ordinal) || cards.Any(c => a.Contains($"#{c}", StringComparison.Ordinal))).ToList();
        Assert.Equal(["Controls.axaml: Border.dialogCard:not(.still)"], entrances);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void The_accent_chosen_colours_the_main_action_the_marks_and_the_edge_of_dialogs(AppTheme theme)
    {
        using var harness = new UiHarness(theme: theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        settings.SelectedSection = settings.Sections.First(s => s.Section == SettingsSection.Appearance);
        UiHarness.Settle();
        // A dialog of the main window wears the ring (the settings have a window of their own).
        var pending = shell.ConfirmAsync("Title", "Message", "OK", destructive: false);
        UiHarness.Settle();
        var card = UiHarness.Find<Border>(window, "OverlayHost").GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("dialogCard"));
        string[] keys = theme == AppTheme.Light
            ? ["Brush.Primary", "Brush.Primary.Hover", "Brush.Selection.Accent", "Brush.Text.Link", "Brush.Nav.Hover", "Brush.Badge", "Brush.Selection", "Brush.Nav.Selected"]
            : ["Brush.Primary", "Brush.Primary.Hover", "Brush.Selection.Accent", "Brush.Text.Link", "Brush.Nav.Hover", "Brush.Badge"];
        var design = keys.ToDictionary(k => k, UiHarness.ResourceColor);

        Assert.Equal(design["Brush.Selection.Accent"], Ring(card));
        Assert.Equal(design["Brush.Primary"], settings.AccentColor);
        Assert.Equal(design["Brush.Primary"], UiHarness.Find<ColorPicker>(window, "AccentPicker").Color);
        Assert.False(settings.HasCustomAccent);
        Assert.False(UiHarness.Find<Button>(window, "ResetAccentButton").IsEffectivelyEnabled);
        Assert.Null(harness.Session.Current.AccentColor);

        var chosen = Color.Parse("#E8710A");
        UiHarness.Find<ColorPicker>(window, "AccentPicker").Color = chosen;
        UiHarness.Settle();
        Assert.Equal("#E8710A", harness.Session.Current.AccentColor);
        Assert.True(settings.HasCustomAccent);
        Assert.Equal(chosen, UiHarness.ResourceColor("Brush.Primary"));
        Assert.All(keys, k => Assert.NotEqual(design[k], UiHarness.ResourceColor(k)));
        Assert.Equal(UiHarness.ResourceColor("Brush.Selection.Accent"), Ring(card));
        // Hovered, the main action is the same colour, darker.
        Assert.True(UiHarness.ResourceColor("Brush.Primary.Hover").ToHsl().L < chosen.ToHsl().L);
        Assert.Equal(chosen.ToHsl().H, UiHarness.ResourceColor("Brush.Primary.Hover").ToHsl().H, 1.0);
        var frame = UiHarness.Capture(window, $"settings-accent-{theme.ToString().ToLowerInvariant()}");
        // The ring is drawn all around the card, just outside it, on the straight edges as at the corners.
        var origin = card.TranslatePoint(default, window)!.Value;
        var ring = UiHarness.ResourceColor("Brush.Selection.Accent");
        UiHarness.AssertColorNear(ring, UiHarness.PixelAt(frame, (int)origin.X - 1, (int)(origin.Y + (card.Bounds.Height / 2))), where: "left edge");
        UiHarness.AssertColorNear(ring, UiHarness.PixelAt(frame, (int)(origin.X + (card.Bounds.Width / 2)), (int)origin.Y - 1), where: "top edge");
        UiHarness.AssertColorNear(ring, UiHarness.PixelAt(frame, (int)(origin.X + card.Bounds.Width), (int)(origin.Y + (card.Bounds.Height / 2))), where: "right edge");

        // The full picker: spectrum, sliders for each component, and the hexadecimal value.
        var button = UiHarness.Find<ColorPicker>(window, "AccentPicker").GetVisualDescendants().OfType<DropDownButton>().First();
        button.Flyout!.ShowAt(button);
        UiHarness.Settle();
        var view = Assert.IsAssignableFrom<Control>(((Flyout)button.Flyout).Content);
        Assert.Contains(view.GetVisualDescendants().OfType<ColorSpectrum>(), c => c.Color == chosen);
        button.Flyout.Hide();
        shell.CloseOverlayCommand.Execute(null);
        Assert.False(UiHarness.Run(() => pending));
        settings.CloseCommand.Execute(null);
        UiHarness.Settle();
        UiHarness.Capture(window, $"mailbox-accent-{theme.ToString().ToLowerInvariant()}");

        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        Assert.Equal(chosen, settings.AccentColor);
        settings.ResetAccentCommand.Execute(null);
        UiHarness.Settle();
        Assert.Null(harness.Session.Current.AccentColor);
        Assert.All(keys, k => Assert.Equal(design[k], UiHarness.ResourceColor(k)));
        Assert.Equal(design["Brush.Primary"], settings.AccentColor);
        window.Close();
    }

    /// <summary>Whatever the colour chosen, in both themes, what is drawn from it can be read where it is shown.</summary>
    [AvaloniaTheory]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    [InlineData("#FFFF00")]
    [InlineData("#0000FF")]
    [InlineData("#FF0000")]
    [InlineData("#00FF00")]
    [InlineData("#7F7F7F")]
    [InlineData("#E8710A")]
    public void Any_accent_gives_readable_shades(string accent)
    {
        var app = Avalonia.Application.Current!;
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Color Token(string key) => app.TryGetResource(key, theme, out var value) && value is ISolidColorBrush brush ? brush.Color : throw new InvalidOperationException(key);
            var surfaces = new AccentPalette.Surfaces(Token("Brush.Surface.Card"), Token("Brush.Selection"), Token("Brush.Nav.Background"), Token("Brush.Toast"));
            var palette = AccentPalette.Build(Color.Parse(accent), surfaces);
            Color Shade(string key) => ((ISolidColorBrush)palette[key]).Color;
            void Readable(Color foreground, Color background, double minimum, string what) =>
                Assert.True(AccentPalette.Contrast(foreground, background) >= minimum, $"{theme} {accent}: {what} = {AccentPalette.Contrast(foreground, background):0.00}:1 (needs {minimum}:1)");

            Readable(Shade("Brush.Primary.Foreground"), Shade("Brush.Primary"), 4.5, "text of the main action");
            Readable(Shade("Brush.Primary.Foreground"), Shade("Brush.Primary.Hover"), 4.5, "text of the main action hovered");
            Readable(Shade("Brush.Primary"), surfaces.Navigation, 1.5, "main action on the navigation");
            Readable(Shade("Brush.Text.Link"), surfaces.Card, 4.5, "link on a card");
            // Light theme: the selected row and folder are tinted with the accent; dark theme: they stay neutral.
            var selection = palette.ContainsKey("Brush.Selection") ? Shade("Brush.Selection") : surfaces.Selection;
            var selectedFolder = palette.ContainsKey("Brush.Nav.Selected") ? Shade("Brush.Nav.Selected") : Token("Brush.Nav.Selected");
            Assert.Equal(theme == Avalonia.Styling.ThemeVariant.Light, palette.ContainsKey("Brush.Selection"));
            Readable(Shade("Brush.Selection.Accent"), selection, 4.5, "mark on a selected row");
            Readable(Shade("Brush.Text.Link"), selection, 4.5, "link on a selected row");
            Readable(Token("Brush.Text.Primary"), selection, 4.5, "text of a selected row");
            Readable(Token("Brush.Nav.Selected.Foreground"), selectedFolder, 4.5, "selected folder");
            Readable(Token("Brush.Text.Primary"), Shade("Brush.Badge"), 4.5, "text on a badge");
            Readable(Token("Brush.Nav.Foreground"), Shade("Brush.Nav.Hover"), 4.5, "folder hovered");
            Readable(Shade("Brush.Toast.Action"), surfaces.Toast, 4.5, "action of a notification");
            Assert.Equal(0, Shade("Brush.Nav.Idle").A);
        }
    }

    /// <summary>
    /// Check boxes, switches and sliders take the accent of the application, not the colour of the system that
    /// Fluent reads when it loads: in both themes, hovered and pressed included.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Fluent_controls_take_the_accent_of_the_application(AppTheme theme)
    {
        using var harness = new UiHarness(theme: theme);
        var slider = new Slider { Value = 30, Width = 200 };
        var toggle = new ToggleSwitch { IsChecked = true };
        var check = new CheckBox { IsChecked = true };
        var window = new Window { Content = new StackPanel { Children = { slider, toggle, check } } };
        window.Show();
        UiHarness.Settle();
        var accent = UiHarness.ResourceColor("Brush.Selection.Accent");
        Color Part<T>(Control control, string name) where T : Control =>
            control.GetVisualDescendants().OfType<T>().First(c => c.Name == name) switch
            {
                TemplatedControl t => ((ISolidColorBrush)t.Background!).Color,
                Border b => ((ISolidColorBrush)b.Background!).Color,
                _ => throw new InvalidOperationException(name),
            };

        Assert.Equal(accent, Part<Thumb>(slider, "thumb"));
        Assert.Equal(accent, Part<RepeatButton>(slider, "PART_DecreaseButton"));
        Assert.Equal(accent, Part<Border>(toggle, "SwitchKnobBounds"));
        Assert.Equal(accent, Part<Border>(check, "NormalRectangle"));
        foreach (var key in new[] { "ToggleSwitchFillOnPointerOver", "SliderThumbBackgroundPressed", "CheckBoxCheckBackgroundFillCheckedPointerOver" })
        {
            Assert.Equal(accent.ToHsl().H, UiHarness.ResourceColor(key).ToHsl().H, 1.0);
        }

        window.Close();
    }

    /// <summary>The ring is part of the shadow, outside the card: its content cannot cover the rounded corners.</summary>
    [AvaloniaFact]
    public void Every_dialog_card_has_the_ring_of_the_accent_outside_it()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        var question = shell.ConfirmAsync("Title", "Message", "Yes", destructive: false);
        UiHarness.Settle();
        var host = UiHarness.Find<Border>(window, "OverlayHost");
        var card = host.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("card"));
        Assert.Equal(UiHarness.ResourceColor("Brush.Selection.Accent"), Ring(card));
        Assert.Equal(default, card.BorderThickness);
        shell.CloseOverlayCommand.Execute(null);
        UiHarness.Run(() => question);
        window.Close();
    }

    /// <summary>The colour of the one-pixel ring among the shadows of <paramref name="card"/>.</summary>
    private static Color Ring(Border card)
    {
        var shadows = card.BoxShadow;
        return Enumerable.Range(0, shadows.Count).Select(i => shadows[i]).Single(s => s is { Spread: 1, Blur: 0, OffsetX: 0, OffsetY: 0 }).Color;
    }

    [GeneratedRegex("""<Border\s+Name="(?<name>\w+)"\s+Classes="[^"]*\bdialogCard\b""")]
    private static partial Regex DialogCardName();

    [GeneratedRegex("""<Style Selector="(?<selector>[^"]+)"[^>]*>.*?</Style>""", RegexOptions.Singleline)]
    private static partial Regex StyleBlock();
}

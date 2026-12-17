// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using Avalonia.Media;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Tests.ViewModels;

/// <summary>The palettes offered, the colours drawn from a palette, and the contrast they keep.</summary>
public sealed class ThemePalettesTests
{
    private static Color Of(IReadOnlyDictionary<string, object> tokens, string key) => ((ISolidColorBrush)tokens[key]).Color;

    private static double Contrast(Color a, Color b)
    {
        static double L(Color c)
        {
            static double C(byte v) => v / 255.0 <= 0.03928 ? v / 255.0 / 12.92 : Math.Pow(((v / 255.0) + 0.055) / 1.055, 2.4);
            return (0.2126 * C(c.R)) + (0.7152 * C(c.G)) + (0.0722 * C(c.B));
        }

        var (h, l) = (Math.Max(L(a), L(b)), Math.Min(L(a), L(b)));
        return (h + 0.05) / (l + 0.05);
    }

    [Theory]
    [InlineData(ColorPalette.Ocean)]
    [InlineData(ColorPalette.Forest)]
    [InlineData(ColorPalette.Plum)]
    public void Every_palette_offered_reads_well_in_light_and_dark(ColorPalette palette)
    {
        foreach (var dark in new[] { false, true })
        {
            var colors = ThemePalettes.Builtin(palette, dark)!;
            Assert.Empty(ThemePalettes.Check(colors));
            var tokens = ThemePalettes.Tokens(colors, dark);
            var card = Of(tokens, "Brush.Surface.Card");
            Assert.True(Contrast(Of(tokens, "Brush.Text.Link"), card) >= 4.5);
            Assert.True(Contrast(Of(tokens, "Brush.Primary.Foreground"), Of(tokens, "Brush.Primary")) >= 4.5);
            Assert.True(Contrast(Of(tokens, "Brush.Nav.Foreground"), Of(tokens, "Brush.Nav.Background")) >= 4.5);
        }
    }

    [Theory]
    [InlineData("#000000", "#000000", "#000000", "#000000", "#000000", "#000000", "#000000")]
    [InlineData("#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF")]
    [InlineData("#808080", "#7F7F7F", "#818181", "#808080", "#808080", "#FF0000", "#808080")]
    [InlineData("#FF0000", "#00FF00", "#0000FF", "#FFFF00", "#00FFFF", "#FF00FF", "#FF0000")]
    public void Extreme_colours_are_named_then_fixed_and_signs_stay_readable(string background, string panels, string navigation, string text, string secondary, string accent, string selection)
    {
        var colors = new PaletteColors(background, panels, navigation, text, secondary, accent, selection);
        var problems = ThemePalettes.Check(colors);
        Assert.NotEmpty(problems);
        Assert.All(problems, p => Assert.True(p.Ratio < p.Required));

        var fixedColors = ThemePalettes.Fix(colors);
        Assert.Equal(colors.Background, fixedColors.Background);
        Assert.Equal(colors.Panels, fixedColors.Panels);
        Assert.Equal(colors.Selection, fixedColors.Selection);
        Assert.True(fixedColors.IsValid);

        // Where a colour cannot reach the contrast on every surface (surfaces far apart), fewer pairs are left, and named.
        var left = ThemePalettes.Check(fixedColors);
        Assert.True(left.Count <= problems.Count, $"{left.Count} > {problems.Count}");

        // Success, warning and error keep a readable colour on the panels whatever the palette, and differ.
        var dark = Contrast(Color.Parse(panels), Colors.Black) < Contrast(Color.Parse(panels), Colors.White);
        var tokens = ThemePalettes.Tokens(fixedColors, dark);
        var card = Of(tokens, "Brush.Surface.Card");
        var signs = new[] { "Brush.Success", "Brush.Warning", "Brush.Error" }.Select(k => Of(tokens, k)).ToList();
        Assert.All(signs, s => Assert.True(Contrast(s, card) >= 4.5 || Contrast(s, card) >= Contrast(Colors.Black, card) - 0.01 || Contrast(s, card) >= Contrast(Colors.White, card) - 0.01));
    }

    [Fact]
    public void A_readable_custom_palette_passes_the_check()
    {
        var colors = new PaletteColors("#F7F3EE", "#FFFFFF", "#EFE6DA", "#1F1A14", "#5A4E40", "#B4531F", "#F3E1CF");
        Assert.Empty(ThemePalettes.Check(colors));
        Assert.Equal(colors, ThemePalettes.Fix(colors));
    }

    [Theory]
    [InlineData("#a1B2c3", true)]
    [InlineData("#000000", true)]
    [InlineData("red", false)]
    [InlineData("#12345", false)]
    [InlineData("#1234567", false)]
    [InlineData("url(x)", false)]
    [InlineData("#12345G", false)]
    [InlineData(null, false)]
    public void Only_plain_colours_are_accepted(string? value, bool accepted) => Assert.Equal(accepted, PaletteColors.IsColor(value));

    [Fact]
    public void Preferences_keep_a_valid_palette_and_drop_anything_else()
    {
        var custom = new CustomPalette(ThemePalettes.Builtin(ColorPalette.Ocean, false)!, ThemePalettes.Builtin(ColorPalette.Ocean, true)! with { Text = "#e6eef5" });
        var kept = new UserPreferences { Palette = ColorPalette.Custom, CustomColors = custom }.Normalize();
        Assert.Equal(ColorPalette.Custom, kept.Palette);
        Assert.Equal("#E6EEF5", kept.CustomColors!.Dark.Text);

        // A custom palette with a value that is not a colour: the design's own colours, nothing half applied.
        var broken = new UserPreferences { Palette = ColorPalette.Custom, CustomColors = custom with { Light = custom.Light with { Panels = "url(evil.png)" } } }.Normalize();
        Assert.Equal(ColorPalette.Original, broken.Palette);
        Assert.Null(broken.CustomColors);

        // An unknown palette number from a newer version or a damaged file.
        Assert.Equal(ColorPalette.Original, new UserPreferences { Palette = (ColorPalette)42 }.Normalize().Palette);
    }

    [Fact]
    public void A_palette_goes_through_a_settings_file_and_an_older_file_keeps_the_original_colours()
    {
        var custom = new CustomPalette(ThemePalettes.Builtin(ColorPalette.Plum, false)!, ThemePalettes.Builtin(ColorPalette.Plum, true)!);
        var bytes = SettingsBackup.Write(new UserPreferences { Palette = ColorPalette.Custom, CustomColors = custom, AccentColor = "#123456" });
        var read = SettingsBackup.Read(bytes, new UserPreferences())!;
        Assert.Equal(ColorPalette.Custom, read.Palette);
        Assert.Equal(custom, read.CustomColors);
        Assert.Equal("#123456", read.AccentColor);

        var older = Encoding.UTF8.GetBytes("""{"shirmail":"settings","format":1,"preferences":{"theme":"Dark","accentColor":"#AA3366"}}""");
        var fromOlder = SettingsBackup.Read(older, new UserPreferences())!;
        Assert.Equal(ColorPalette.Original, fromOlder.Palette);
        Assert.Null(fromOlder.CustomColors);
        Assert.Equal("#AA3366", fromOlder.AccentColor);

        // A file whose palette carries something else than colours: refused field by field, the rest of the file kept.
        var hostile = Encoding.UTF8.GetBytes("""{"shirmail":"settings","format":1,"preferences":{"theme":"Dark","palette":"Custom","customColors":{"light":{"background":"</style><script>","panels":"#FFFFFF","navigation":"#FFFFFF","text":"#000000","secondaryText":"#333333","accent":"#0000FF","selection":"#EEEEEE"},"dark":null}}}""");
        var fromHostile = SettingsBackup.Read(hostile, new UserPreferences())!;
        Assert.Equal(ColorPalette.Original, fromHostile.Palette);
        Assert.Null(fromHostile.CustomColors);
        Assert.Equal(AppTheme.Dark, fromHostile.Theme);
    }
}

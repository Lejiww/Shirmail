// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Media;
using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.Services;

/// <summary>A pair of colours a palette must keep readable: which ones, the contrast they have and the one they need.</summary>
public sealed record ContrastProblem(PaletteContrastPair Pair, double Ratio, double Required);

/// <summary>The pairs of colours checked in a palette (WCAG 2.2: 4.5:1 for text, 3:1 for what must be seen).</summary>
public enum PaletteContrastPair
{
    TextOnBackground,
    TextOnPanels,
    TextOnNavigation,
    TextOnSelection,
    SecondaryOnBackground,
    SecondaryOnPanels,
    AccentOnBackground,
    AccentOnNavigation,
}

/// <summary>
/// The palettes offered besides the design's own (Ocean, Forest, Plum), and the tokens of any palette: the seven colours
/// a user sets per mode, and everything drawn from them (surfaces hovered or pressed, borders, separators, badges,
/// navigation states, the accent and its links, focus and selection marks, and readable states of security signs).
/// </summary>
public static class ThemePalettes
{
    public const double TextContrast = 4.5;
    public const double GraphicContrast = 3.0;

    private static readonly PaletteColors OceanLight = new("#EEF3F7", "#FFFFFF", "#E1EAF1", "#0F1C2A", "#475B6E", "#1D6FA8", "#DCEAF5");
    private static readonly PaletteColors OceanDark = new("#0F1A24", "#172532", "#132029", "#E6EEF5", "#9DB0C2", "#4FA8E0", "#213649");
    private static readonly PaletteColors ForestLight = new("#F1F4EF", "#FFFFFF", "#E3EADF", "#18221A", "#4B5A4D", "#2F7A3E", "#E0EDDF");
    private static readonly PaletteColors ForestDark = new("#141A15", "#1D251E", "#18201A", "#E7EEE6", "#A3B3A3", "#6CC07D", "#283528");
    private static readonly PaletteColors PlumLight = new("#F5F1F6", "#FFFFFF", "#ECE3EE", "#211A24", "#5B4D60", "#7B3F8C", "#EFE2F2");
    private static readonly PaletteColors PlumDark = new("#1B1520", "#251D2B", "#201926", "#F0E8F2", "#B6A6BC", "#C58BD6", "#33283B");

    // Signs that must stay recognizable whatever the palette: kept in their hue, moved in lightness until they read.
    private static readonly Color Success = Color.Parse("#188038");
    private static readonly Color Warning = Color.Parse("#A15700");
    private static readonly Color Error = Color.Parse("#C5221F");

    /// <summary>The colours of a built-in palette, or null for the design's own (read from its resources).</summary>
    public static PaletteColors? Builtin(ColorPalette palette, bool dark) => palette switch
    {
        ColorPalette.Ocean => dark ? OceanDark : OceanLight,
        ColorPalette.Forest => dark ? ForestDark : ForestLight,
        ColorPalette.Plum => dark ? PlumDark : PlumLight,
        _ => null,
    };

    /// <summary>The colours shown for <paramref name="preferences"/> in a mode, when they are not the design's own.</summary>
    public static PaletteColors? Of(UserPreferences preferences, bool dark)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return preferences.Palette == ColorPalette.Custom
            ? preferences.CustomColors is { } custom ? dark ? custom.Dark : custom.Light : null
            : Builtin(preferences.Palette, dark);
    }

    /// <summary>
    /// The tokens of <paramref name="colors"/>, above those of the design. <paramref name="accent"/> replaces the
    /// palette's accent (the accent the user chose apart from any palette, kept when the palette changes).
    /// </summary>
    public static IReadOnlyDictionary<string, object> Tokens(PaletteColors colors, bool dark, string? accent = null)
    {
        ArgumentNullException.ThrowIfNull(colors);
        var (background, panels, navigation) = (Parse(colors.Background), Parse(colors.Panels), Parse(colors.Navigation));
        var (text, secondary, selection) = (Parse(colors.Text), Parse(colors.SecondaryText), Parse(colors.Selection));
        var fill = accent is not null && Color.TryParse(accent, out var chosen) ? chosen : Parse(colors.Accent);
        var toast = dark ? Mix(panels, Colors.White, 0.12) : Mix(text, Colors.Black, 0.2);

        var tokens = new Dictionary<string, object>(StringComparer.Ordinal);
        void Set(string key, Color color) => tokens[key] = Brush(color);

        Set("Brush.Surface.App", background);
        Set("Brush.Surface.Sidebar", Mix(background, navigation, 0.5));
        Set("Brush.Surface.Card", panels);
        var menu = dark ? Mix(panels, Colors.White, 0.05) : panels;
        var menuBorder = Mix(menu, text, dark ? 0.16 : 0.10);
        Set("Brush.Menu.Background", menu);
        Set("MenuFlyoutPresenterBackground", menu);
        Set("Brush.Menu.Border", menuBorder);
        Set("MenuFlyoutPresenterBorderBrush", menuBorder);
        Set("Brush.Surface.Hover", Mix(panels, text, dark ? 0.08 : 0.10));
        Set("Brush.Surface.Pressed", Mix(panels, text, dark ? 0.12 : 0.16));
        Set("Brush.Text.Primary", text);
        Set("Brush.Text.Secondary", secondary);
        Set("Brush.Icon", secondary);
        Set("Brush.Icon.Empty", Mix(panels, secondary, 0.6));
        Set("Brush.Divider", Mix(panels, text, dark ? 0.08 : 0.06));
        Set("Brush.Border", Mix(panels, text, dark ? 0.14 : 0.10));
        Set("Brush.Badge.Neutral", Mix(panels, text, 0.08));

        var header = Mix(navigation, dark ? Colors.Black : text, 0.05);
        Set("Brush.Header", header);
        Set("Brush.Header.Foreground", text);
        Set("Brush.Header.Search", Mix(header, panels, dark ? 0.5 : 0.7));
        Set("Brush.Header.Search.Hover", Mix(header, panels, dark ? 0.7 : 1.0));
        Set("Brush.Header.Search.Foreground", secondary);

        var rowHover = Mix(panels, text, dark ? 0.06 : 0.07);
        Set("Brush.Row.Hover", rowHover);
        tokens["Brush.Row.Idle"] = Brush(new Color(0, rowHover.R, rowHover.G, rowHover.B));
        Set("Brush.Row.Pressed", Mix(panels, text, dark ? 0.10 : 0.11));

        Set("Brush.Nav.Background", navigation);
        Set("Brush.Nav.Foreground", text);
        Set("Brush.Nav.Muted", secondary);
        Set("Brush.Nav.Selected.Foreground", text);
        Set("Brush.Nav.Badge", Mix(navigation, text, 0.10));
        Set("Brush.Nav.Badge.Foreground", text);
        Set("Brush.Nav.Divider", Mix(navigation, text, 0.10));
        Set("Brush.Toast", toast);

        // The accent: its fill, links, marks and the Fluent controls, readable on these surfaces.
        var accentTokens = AccentPalette.Build(fill, new AccentPalette.Surfaces(panels, selection, navigation, toast));
        foreach (var (key, value) in accentTokens)
        {
            tokens[key] = value;
        }

        var mark = ((ISolidColorBrush)accentTokens["Brush.Selection.Accent"]).Color;
        foreach (var (key, value) in AccentPalette.Controls(mark, dark))
        {
            tokens[key] = value;
        }

        // The selection is the user's own colour; the selected folder is the navigation tinted with the accent.
        Set("Brush.Selection", selection);
        Set("Brush.Nav.Selected", Mix(navigation, fill, dark ? 0.30 : 0.26));

        // Security and state signs keep their meaning (green, orange, red) and stay readable on these surfaces.
        Set("Brush.Success", AccentPalette.Readable(dark ? Lighter(Success) : Success, TextContrast, panels, background));
        Set("Brush.Warning", AccentPalette.Readable(dark ? Lighter(Warning) : Warning, TextContrast, panels, background));
        Set("Brush.Error", AccentPalette.Readable(dark ? Lighter(Error) : Error, TextContrast, panels, background));
        return tokens;
    }

    /// <summary>The pairs of <paramref name="colors"/> that cannot be read well enough, the worst first.</summary>
    public static IReadOnlyList<ContrastProblem> Check(PaletteColors colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (!colors.IsValid)
        {
            return [];
        }

        var (background, panels, navigation) = (Parse(colors.Background), Parse(colors.Panels), Parse(colors.Navigation));
        var (text, secondary, selection, accent) = (Parse(colors.Text), Parse(colors.SecondaryText), Parse(colors.Selection), Parse(colors.Accent));
        (PaletteContrastPair Pair, Color A, Color B, double Required)[] pairs =
        [
            (PaletteContrastPair.TextOnBackground, text, background, TextContrast),
            (PaletteContrastPair.TextOnPanels, text, panels, TextContrast),
            (PaletteContrastPair.TextOnNavigation, text, navigation, TextContrast),
            (PaletteContrastPair.TextOnSelection, text, selection, TextContrast),
            (PaletteContrastPair.SecondaryOnBackground, secondary, background, TextContrast),
            (PaletteContrastPair.SecondaryOnPanels, secondary, panels, TextContrast),
            (PaletteContrastPair.AccentOnBackground, accent, background, GraphicContrast),
            (PaletteContrastPair.AccentOnNavigation, accent, navigation, GraphicContrast),
        ];
        return [.. pairs
            .Select(p => new ContrastProblem(p.Pair, Math.Round(AccentPalette.Contrast(p.A, p.B), 2), p.Required))
            .Where(p => p.Ratio < p.Required)
            .OrderBy(p => p.Ratio / p.Required)];
    }

    /// <summary>
    /// The colours moved, in lightness only and as little as needed, until every pair reads: text and secondary text
    /// away from the surfaces, then the accent. The surfaces and the selection the user chose do not change.
    /// </summary>
    public static PaletteColors Fix(PaletteColors colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (!colors.IsValid)
        {
            return colors;
        }

        Color[] surfaces = [Parse(colors.Background), Parse(colors.Panels), Parse(colors.Navigation), Parse(colors.Selection)];
        var text = Best(Parse(colors.Text), TextContrast, surfaces);
        var secondary = Best(Parse(colors.SecondaryText), TextContrast, surfaces[0], surfaces[1]);
        var accent = Best(Parse(colors.Accent), GraphicContrast, surfaces[0], surfaces[2]);
        return colors with { Text = Hex(text), SecondaryText = Hex(secondary), Accent = Hex(accent) };
    }

    // The colour moved until it reads on every surface; when no colour can (surfaces too far apart), the one that
    // reads best on the worst of them, never worse than the colour chosen.
    private static Color Best(Color color, double minimum, params Color[] surfaces)
    {
        double Worst(Color c) => surfaces.Min(s => AccentPalette.Contrast(c, s));
        var moved = AccentPalette.Readable(color, minimum, surfaces);
        return Worst(moved) >= minimum
            ? moved
            : new[] { color, moved, Colors.Black, Colors.White }.MaxBy(Worst);
    }

    /// <summary>The colour as <c>#RRGGBB</c>.</summary>
    public static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static Color Parse(string value) => Color.Parse(value);

    private static Color Lighter(Color color) => Mix(color, Colors.White, 0.45);

    private static Color Mix(Color from, Color to, double amount) => new(
        255,
        (byte)Math.Round(from.R + ((to.R - from.R) * amount)),
        (byte)Math.Round(from.G + ((to.G - from.G) * amount)),
        (byte)Math.Round(from.B + ((to.B - from.B) * amount)));

    private static Avalonia.Media.Immutable.ImmutableSolidColorBrush Brush(Color color) => new(color);
}

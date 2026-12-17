// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.Services;

/// <summary>Applies theme, text scale and density preferences to the application resources.</summary>
public sealed class AppearanceService
{
    /// <summary>Text and icon sizes at 100 %, scaled by the text size setting (same values as Tokens.axaml).</summary>
    internal static readonly (string Key, double Base)[] TextSizes =
    [
        ("FontSize.Badge", 11),
        ("FontSize.Caption", 12),
        ("FontSize.Secondary", 13),
        ("FontSize.Body", 14),
        ("FontSize.Subtitle", 15),
        ("FontSize.ListTitle", 19),
        ("FontSize.AppTitle", 14),
        ("FontSize.ReadingTitle", 24),
        ("FontSize.Avatar", 15),
        ("LineHeight.Body", 24),
        ("Size.Icon", 16),
        ("Size.Icon.Tiny", 9),
        ("Size.Icon.Mini", 10),
        ("Size.Icon.Caption", 11),
        ("Size.Icon.Inline", 12),
        ("Size.Icon.Small", 13),
        ("Size.Icon.Body", 14),
        ("Size.Icon.Subtitle", 15),
        ("Size.Icon.Prominent", 17),
        ("Size.Icon.Header", 18),
        ("Size.Icon.Status", 20),
        ("Size.Icon.Feature", 22),
        ("Size.Icon.Placeholder", 28),
        ("Size.Icon.Hero", 30),
        ("Size.Icon.Large", 40),
    ];

    /// <summary>Control sizes at 100 %: they grow with larger text but never shrink below these click targets.</summary>
    internal static readonly (string Key, double Base)[] ControlSizes =
    [
        ("Size.Header", 40),
        ("Size.HeaderButton", 32),
        ("Size.IconButton", 32),
        ("Size.IconButton.Small", 26),
        ("Size.Control", 34),
        ("Size.Search", 30),
        ("Size.UserAvatar", 26),
        ("Size.ReadingAvatar", 40),
        ("Width.Navigation", 232),
        ("Width.Navigation.Collapsed", 60),
    ];

    internal static readonly (string Key, double Comfortable, double Compact, double Spacious)[] DensitySizes =
    [
        ("Size.NavItem", 34, 28, 38),
        ("Size.MessageRow", 62, 52, 84),
        ("Size.Avatar", 30, 26, 36),
    ];

    /// <summary>The accent of the design in the theme shown (read while the settings give no colour).</summary>
    public Color DefaultAccent() =>
        Avalonia.Application.Current is { } app && app.TryGetResource("Brush.Primary", app.ActualThemeVariant, out var value) && value is ISolidColorBrush brush
            ? brush.Color
            : Colors.Teal;

    // The colours in force (palette, its colours, accent), so that the same ones are not drawn again.
    private string? _colors;

    /// <summary>
    /// Raised after the colours changed without the theme changing (another palette, accent or custom colour): the web
    /// pages (reader, editor), which copy the colours once, read them again.
    /// </summary>
    public static event EventHandler? ColorsChanged;

    /// <summary>
    /// Draws the colour tokens of both themes and places them above those of the design: the palette's surfaces and
    /// text with everything drawn from them, and the accent (the palette's, or the one chosen apart from any palette).
    /// The design's own palette without an accent brings the design's tokens back. In every case the Fluent controls
    /// take the accent in force, which they would otherwise take from the system.
    /// </summary>
    private void ApplyColors(Avalonia.Application app, UserPreferences preferences)
    {
        var accent = preferences.Palette == ColorPalette.Custom ? null : preferences.AccentColor;
        var key = string.Join('|', preferences.Palette, accent, preferences.CustomColors);
        if (key == _colors)
        {
            return;
        }

        var first = _colors is null;
        _colors = key;
        app.Resources.ThemeDictionaries.Remove(ThemeVariant.Light);
        app.Resources.ThemeDictionaries.Remove(ThemeVariant.Dark);
        Color? chosen = accent is not null && Color.TryParse(accent, out var color) ? color : null;
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var dark = theme == ThemeVariant.Dark;
            var tokens = new ResourceDictionary();
            if (ThemePalettes.Of(preferences, dark) is { } colors)
            {
                foreach (var (name, value) in ThemePalettes.Tokens(colors, dark, accent))
                {
                    tokens[name] = value;
                }

                app.Resources.ThemeDictionaries[theme] = tokens;
                continue;
            }

            Color Surface(string name) => app.TryGetResource(name, theme, out var value) && value is ISolidColorBrush brush ? brush.Color : Colors.Gray;
            var mark = Surface("Brush.Selection.Accent");
            if (chosen is { } custom)
            {
                var surfaces = new AccentPalette.Surfaces(Surface("Brush.Surface.Card"), Surface("Brush.Selection"), Surface("Brush.Nav.Background"), Surface("Brush.Toast"));
                foreach (var (name, value) in AccentPalette.Build(custom, surfaces))
                {
                    tokens[name] = value;
                }

                mark = ((ISolidColorBrush)tokens["Brush.Selection.Accent"]!).Color;
            }

            foreach (var (name, value) in AccentPalette.Controls(mark, dark))
            {
                tokens[name] = value;
            }

            app.Resources.ThemeDictionaries[theme] = tokens;
        }

        if (!first)
        {
            ColorsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The colours of the design's own palette in a mode, as the settings start a custom palette from them.</summary>
    public PaletteColors OriginalColors(bool dark)
    {
        var app = Avalonia.Application.Current;
        var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;

        // Read below the tokens drawn here: the design's own values.
        string Read(string name)
        {
            if (app?.Resources.MergedDictionaries.Count > 0)
            {
                foreach (var dictionary in app.Resources.MergedDictionaries.OfType<IResourceProvider>())
                {
                    if (dictionary.TryGetResource(name, theme, out var value) && value is ISolidColorBrush brush)
                    {
                        return ThemePalettes.Hex(brush.Color);
                    }
                }
            }

            return app is not null && app.TryGetResource(name, theme, out var any) && any is ISolidColorBrush found ? ThemePalettes.Hex(found.Color) : "#808080";
        }

        return new PaletteColors(Read("Brush.Surface.App"), Read("Brush.Surface.Card"), Read("Brush.Nav.Background"), Read("Brush.Text.Primary"),
            Read("Brush.Text.Secondary"), Read("Brush.Primary"), Read("Brush.Selection"));
    }

    // A resource written again, even with the same value, makes every view that reads it lay itself out again.
    private static void Set(Avalonia.Application app, string key, double value)
    {
        if (!app.Resources.TryGetValue(key, out var current) || current is not double shown || shown != value)
        {
            app.Resources[key] = value;
        }
    }

    public void Apply(UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var app = Avalonia.Application.Current ?? throw new InvalidOperationException("Avalonia application is not initialized.");
        var normalized = preferences.Normalize();

        app.RequestedThemeVariant = normalized.Theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        ApplyColors(app, normalized);

        foreach (var (key, baseSize) in TextSizes)
        {
            Set(app, key, Math.Round(baseSize * normalized.TextScale, 1));
        }

        var growth = Math.Max(1.0, normalized.TextScale);
        foreach (var (key, baseSize) in ControlSizes)
        {
            Set(app, key, Math.Round(baseSize * growth, 1));
        }

        foreach (var (key, comfortable, compact, spacious) in DensitySizes)
        {
            var size = normalized.Density switch
            {
                UiDensity.Compact => compact,
                UiDensity.Spacious => spacious,
                _ => comfortable,
            };
            Set(app, key, size * growth);
        }
    }
}

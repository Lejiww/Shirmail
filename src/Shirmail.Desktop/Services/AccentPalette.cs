// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Media;

namespace Shirmail.Desktop.Services;

/// <summary>
/// The accent tokens of one theme, drawn from a single colour: the fill of the main action and its darker
/// hover and pressed shades, a readable shade for links and selection marks, and tints for badges and for the
/// hover of the navigation; in the light theme also the selected mail row and folder. Any colour gives a usable palette: shades move until they contrast with the
/// surface they sit on (WCAG 4.5:1 for text).
/// </summary>
internal static class AccentPalette
{
    /// <summary>The surfaces of a theme the accent is drawn on.</summary>
    public sealed record Surfaces(Color Card, Color Selection, Color Navigation, Color Toast);

    private static readonly Color Light = Colors.White;
    private static readonly Color Dark = Color.Parse("#18181B");

    // A fill darker or lighter than this band disappears on the navigation or on a card.
    private const double MinFillLightness = 0.30;
    private const double MaxFillLightness = 0.62;
    private const double TextContrast = 4.5;
    private const double FillContrast = 1.5;

    public static IReadOnlyDictionary<string, object> Build(Color accent, Surfaces surfaces)
    {
        ArgumentNullException.ThrowIfNull(surfaces);
        var fill = WithLightness(accent, Math.Clamp(accent.ToHsl().L, MinFillLightness, MaxFillLightness));
        // A vivid yellow or green is as light as the light navigation: it darkens until the main action stands out.
        fill = Readable(fill, FillContrast, surfaces.Navigation);
        // White text on the fill; dark text when the fill is light enough for it to be read, hovered too; in
        // between (a mid grey, a pure red), the fill darkens until white text can be read on it.
        var onFill = Light;
        if (Contrast(Light, fill) < TextContrast)
        {
            if (Contrast(Dark, Shade(fill, -0.05)) >= TextContrast)
            {
                onFill = Dark;
            }
            else
            {
                fill = Readable(fill, TextContrast, Light);
            }
        }

        var hover = Shade(fill, -0.05);
        var pressed = Shade(fill, -0.10);
        var darkTheme = Luminance(surfaces.Card) < 0.18;

        // Light theme: the selected mail row and the selected folder are greys tinted with the accent, the
        // navigation hovers with a lighter tint. Dark theme: neutral selections, a stronger tint on hover.
        var selection = darkTheme ? surfaces.Selection : Mix(surfaces.Card, fill, 0.10);
        var mark = Readable(accent, TextContrast, surfaces.Card, selection);
        var navigationHover = Mix(surfaces.Navigation, fill, darkTheme ? 0.24 : 0.14);
        var navigationPressed = Mix(surfaces.Navigation, fill, darkTheme ? 0.32 : 0.22);

        var tokens = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["SystemAccentColor"] = mark,
            ["SystemAccentColorDark1"] = Shade(mark, -0.06),
            ["SystemAccentColorDark2"] = Shade(mark, -0.12),
            ["SystemAccentColorDark3"] = Shade(mark, -0.18),
            ["SystemAccentColorLight1"] = Shade(mark, 0.06),
            ["SystemAccentColorLight2"] = Shade(mark, 0.12),
            ["SystemAccentColorLight3"] = Shade(mark, 0.18),
            ["Brush.Primary"] = Brush(fill),
            ["Brush.Primary.Hover"] = Brush(hover),
            ["Brush.Primary.Pressed"] = Brush(pressed),
            ["Brush.Primary.Foreground"] = Brush(onFill),
            ["Brush.Avatar.User"] = Brush(fill),
            ["Brush.Avatar.User.Foreground"] = Brush(onFill),
            ["Brush.Selection.Accent"] = Brush(mark),
            ["Brush.Text.Link"] = Brush(mark),
            ["Shadow.Dialog"] = Ringed(new BoxShadow { OffsetY = 8, Blur = 32, Color = new Color(0x33, 0, 0, 0) }, mark),
            ["Shadow.Dialog.Raised"] = Ringed(new BoxShadow { OffsetY = 12, Blur = 40, Color = new Color(0x40, 0, 0, 0) }, mark),
            ["Brush.Badge"] = Brush(Mix(surfaces.Card, fill, darkTheme ? 0.28 : 0.14)),
            ["Brush.Nav.Hover"] = Brush(navigationHover),
            ["Brush.Nav.Idle"] = Brush(new Color(0, navigationHover.R, navigationHover.G, navigationHover.B)),
            ["Brush.Nav.Pressed"] = Brush(navigationPressed),
            ["Brush.Toast.Action"] = Brush(Readable(accent, TextContrast, surfaces.Toast)),
            ["Brush.Accent.Gradient"] = Gradient(fill, new RelativePoint(0, 0, RelativeUnit.Relative), new RelativePoint(1, 1, RelativeUnit.Relative), 0.55),
            ["Brush.Accent.Gradient.Horizontal"] = Gradient(fill, new RelativePoint(0, 0.5, RelativeUnit.Relative), new RelativePoint(1, 0.5, RelativeUnit.Relative), 0.6),
            ["Shadow.Accent"] = new BoxShadows(new BoxShadow { OffsetY = 4, Blur = 12, Spread = -4, Color = new Color(0x4D, fill.R, fill.G, fill.B) }),
        };
        if (!darkTheme)
        {
            tokens["Brush.Selection"] = Brush(selection);
            tokens["Brush.Nav.Selected"] = Brush(Mix(surfaces.Navigation, fill, 0.26));
        }

        return tokens;
    }

    // The accent colours of the Fluent controls (check boxes, radio buttons, switches, sliders, focused fields,
    // selected items, text selection): at rest, hovered and pressed. Fluent fixes them from the colour of the
    // system when it loads, so they are set here, from the accent of the application.
    private static readonly string[] ControlsAtRest =
    [
        "SystemControlHighlightAccentBrush", "SystemControlForegroundAccentBrush", "SystemControlBackgroundAccentBrush",
        "SystemControlHighlightAltAccentBrush", "SystemControlHyperlinkTextBrush", "SystemControlRevealFocusVisualBrush",
        "SystemControlHighlightListAccentLowBrush", "SystemControlHighlightListAccentMediumBrush", "SystemControlHighlightListAccentHighBrush",
        "SystemControlHighlightAltListAccentLowBrush", "SystemControlHighlightAltListAccentMediumBrush", "SystemControlHighlightAltListAccentHighBrush",
        "AccentButtonBackground", "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillIndeterminate",
        "CheckBoxCheckBackgroundStrokeIndeterminate", "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke",
        "ToggleSwitchFillOn", "ToggleButtonBackgroundChecked", "SplitButtonBackgroundChecked",
        "SliderThumbBackground", "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
        "TextControlBorderBrushFocused", "TextControlButtonBackgroundPressed", "TextControlButtonForegroundPointerOver",
        "TextControlSelectionHighlightColor", "HyperlinkButtonForeground", "HyperlinkButtonForegroundPointerOver",
        "ComboBoxBackgroundUnfocused", "ComboBoxItemBackgroundSelected", "ComboBoxItemBackgroundSelectedPointerOver",
        "ComboBoxItemBackgroundSelectedPressed", "CalendarDatePickerBackgroundFocused", "CalendarViewSelectedBorderBrush",
        "CalendarViewSelectedHoverBorderBrush", "CalendarViewSelectedPressedBorderBrush", "DatePickerFlyoutPresenterHighlightFill",
        "TimePickerFlyoutPresenterHighlightFill", "TabItemHeaderSelectedPipeFill", "TreeViewItemBackgroundSelected",
        "TreeViewItemBackgroundSelectedPointerOver",
    ];

    private static readonly string[] ControlsHovered =
    [
        "AccentButtonBackgroundPointerOver", "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillIndeterminatePointerOver",
        "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundStrokeIndeterminatePointerOver",
        "RadioButtonOuterEllipseCheckedFillPointerOver", "RadioButtonOuterEllipseCheckedStrokePointerOver", "ToggleSwitchFillOnPointerOver",
        "ToggleSwitchStrokeOnPointerOver", "ToggleButtonBackgroundCheckedPointerOver", "SplitButtonBackgroundCheckedPointerOver",
        "SliderThumbBackgroundPointerOver",
    ];

    private static readonly string[] ControlsPressed =
    [
        "AccentButtonBackgroundPressed", "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundFillIndeterminatePressed",
        "CheckBoxCheckBackgroundStrokeCheckedPressed", "CheckBoxCheckBackgroundStrokeIndeterminatePressed",
        "RadioButtonOuterEllipseCheckedFillPressed", "RadioButtonOuterEllipseCheckedStrokePressed", "ToggleSwitchFillOnPressed",
        "ToggleSwitchStrokeOnPressed", "SplitButtonBackgroundCheckedPressed", "SliderThumbBackgroundPressed",
        "HyperlinkButtonForegroundPressed",
    ];

    /// <summary>
    /// The accent colours of the Fluent controls, from <paramref name="mark"/> (the readable accent of the theme):
    /// hovered a shade further from the background, pressed a shade nearer to it.
    /// </summary>
    public static IReadOnlyDictionary<string, object> Controls(Color mark, bool darkTheme)
    {
        var hovered = Brush(Shade(mark, darkTheme ? 0.06 : -0.05));
        var pressed = Brush(Shade(mark, darkTheme ? -0.06 : -0.10));
        var tokens = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var key in ControlsAtRest)
        {
            tokens[key] = Brush(mark);
        }

        foreach (var key in ControlsHovered)
        {
            tokens[key] = hovered;
        }

        foreach (var key in ControlsPressed)
        {
            tokens[key] = pressed;
        }

        return tokens;
    }

    /// <summary>WCAG contrast ratio of two opaque colours.</summary>
    public static double Contrast(Color a, Color b)
    {
        var (high, low) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (high + 0.05) / (low + 0.05);
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }

    /// <summary>The colour moved away from the backgrounds, in steps of lightness, until it can be read on each of them.</summary>
    internal static Color Readable(Color color, double minimum, params Color[] backgrounds)
    {
        var step = backgrounds.Average(Luminance) < 0.18 ? 0.02 : -0.02;
        var hsl = color.ToHsl();
        for (var lightness = hsl.L; lightness is >= 0 and <= 1; lightness += step)
        {
            var candidate = WithLightness(color, lightness);
            if (backgrounds.All(b => Contrast(candidate, b) >= minimum))
            {
                return candidate;
            }
        }

        return step > 0 ? Light : Colors.Black;
    }

    /// <summary>The shadow of a dialog and, around its card, a thin ring of the accent.</summary>
    private static BoxShadows Ringed(BoxShadow shadow, Color ring) => new(shadow, [new BoxShadow { Spread = 1, Color = ring }]);

    private static Color Shade(Color color, double lightness) => WithLightness(color, Math.Clamp(color.ToHsl().L + lightness, 0, 1));

    private static Color WithLightness(Color color, double lightness)
    {
        var hsl = color.ToHsl();
        return new HslColor(1, hsl.H, hsl.S, lightness).ToRgb();
    }

    private static Color Mix(Color from, Color to, double amount) => new(
        255,
        (byte)Math.Round(from.R + ((to.R - from.R) * amount)),
        (byte)Math.Round(from.G + ((to.G - from.G) * amount)),
        (byte)Math.Round(from.B + ((to.B - from.B) * amount)));

    private static Avalonia.Media.Immutable.ImmutableSolidColorBrush Brush(Color color) => new(color);

    private static IBrush Gradient(Color fill, RelativePoint start, RelativePoint end, double middle) => new LinearGradientBrush
    {
        StartPoint = start,
        EndPoint = end,
        GradientStops =
        {
            new GradientStop(fill, 0),
            new GradientStop(Shade(fill, 0.02), middle),
            new GradientStop(Shade(fill, 0.04), 1),
        },
    }.ToImmutable();
}

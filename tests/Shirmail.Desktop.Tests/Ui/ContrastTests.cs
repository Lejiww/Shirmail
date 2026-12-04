// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>WCAG 2.1 contrast of the design tokens, in both themes (text 4.5:1, large text and icons 3:1).</summary>
public sealed class ContrastTests
{
    public static TheoryData<string, string, string, double> Pairs()
    {
        var data = new TheoryData<string, string, string, double>();
        foreach (var theme in new[] { "Light", "Dark" })
        {
            data.Add(theme, "Brush.Text.Primary", "Brush.Surface.Card", 4.5);
            data.Add(theme, "Brush.Text.Primary", "Brush.Surface.App", 4.5);
            data.Add(theme, "Brush.Text.Secondary", "Brush.Surface.Card", 4.5);
            data.Add(theme, "Brush.Text.Secondary", "Brush.Surface.App", 4.5);
            data.Add(theme, "Brush.Text.Primary", "Brush.Selection", 4.5);
            data.Add(theme, "Brush.Selection.Accent", "Brush.Selection", 4.5);
            data.Add(theme, "Brush.Text.Primary", "Brush.Badge", 4.5);
            data.Add(theme, "Brush.Text.Primary", "Brush.Badge.Neutral", 4.5);
            data.Add(theme, "Brush.Text.Link", "Brush.Surface.Card", 4.5);
            data.Add(theme, "Brush.Primary.Foreground", "Brush.Primary", 4.5);
            data.Add(theme, "Brush.Error", "Brush.Surface.Card", 4.5);
            data.Add(theme, "Brush.Warning", "Brush.Surface.App", 4.5);
            data.Add(theme, "Brush.Avatar.User.Foreground", "Brush.Avatar.User", 4.5);
            data.Add(theme, "Brush.Header.Foreground", "Brush.Header", 3.0);
            data.Add(theme, "Brush.Header.Search.Foreground", "Brush.Header.Search", 3.0);
            data.Add(theme, "Brush.Icon", "Brush.Surface.Card", 3.0);
            for (var i = 0; i < 6; i++)
            {
                data.Add(theme, $"Brush.Avatar.{i}.Foreground", $"Brush.Avatar.{i}", 4.5);
            }

            // Navigation and window bar: anthracite in the dark theme, light greys in the light theme.
            data.Add(theme, "Brush.Nav.Foreground", "Brush.Surface.Sidebar", 4.5);
            data.Add(theme, "Brush.Nav.Muted", "Brush.Surface.Sidebar", 4.5);
            data.Add(theme, "Brush.Nav.Selected.Foreground", "Brush.Nav.Selected", 4.5);
            data.Add(theme, "Brush.Nav.Foreground", "Brush.Nav.Hover", 4.5);
            data.Add(theme, "Brush.Nav.Badge.Foreground", "Brush.Nav.Badge", 4.5);
            data.Add(theme, "Brush.Caption.Close.Foreground", "Brush.Caption.Close", 4.5);
            data.Add(theme, "Brush.Toast.Foreground", "Brush.Toast", 4.5);
            data.Add(theme, "Brush.Toast.Action", "Brush.Toast", 4.5);
            data.Add(theme, "Brush.Text.Link", "Brush.Selection", 4.5);
        }

        return data;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Pairs))]
    public void Token_pair_meets_wcag_contrast(string theme, string foreground, string background, double minimum)
    {
        var variant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var ratio = Ratio(Color(foreground, variant), Color(background, variant));
        Assert.True(ratio >= minimum, $"{theme}: {foreground} on {background} = {ratio:0.00}:1 (needs {minimum}:1)");
    }

    private static Color Color(string key, ThemeVariant variant) =>
        Avalonia.Application.Current!.TryGetResource(key, variant, out var value) && value is ISolidColorBrush brush
            ? brush.Color
            : throw new InvalidOperationException($"Missing token {key}");

    private static double Ratio(Color a, Color b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }
}

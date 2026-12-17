// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Preferences;

/// <summary>The colours of the interface: the design's own, three others, or the user's.</summary>
public enum ColorPalette
{
    Original,
    Ocean,
    Forest,
    Plum,
    Custom,
}

/// <summary>
/// The colours of one mode (light or dark) a user can set, as <c>#RRGGBB</c>; every other colour of the interface
/// (hover, pressed, borders, badges, links, focus) is drawn from them. Nothing else is accepted: no style, no path.
/// </summary>
public sealed record PaletteColors(string Background, string Panels, string Navigation, string Text, string SecondaryText, string Accent, string Selection)
{
    /// <summary>The colours, in the order they are shown and checked.</summary>
    public IReadOnlyList<string> All => [Background, Panels, Navigation, Text, SecondaryText, Accent, Selection];

    public bool IsValid => All.All(IsColor);

    /// <summary>True for exactly <c>#RRGGBB</c>.</summary>
    public static bool IsColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept(HexDigits) < 0;

    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>The same colours in upper case, or null when one is not a colour.</summary>
    public PaletteColors? Normalize() => IsValid
        ? new PaletteColors(Upper(Background), Upper(Panels), Upper(Navigation), Upper(Text), Upper(SecondaryText), Upper(Accent), Upper(Selection))
        : null;

    private static string Upper(string value) => value.ToUpperInvariant();
}

/// <summary>A palette of the user's: its light and its dark colours.</summary>
public sealed record CustomPalette(PaletteColors Light, PaletteColors Dark)
{
    /// <summary>Both modes checked; null when either is missing or not made of colours.</summary>
    public CustomPalette? Normalize() =>
        Light?.Normalize() is { } light && Dark?.Normalize() is { } dark ? new CustomPalette(light, dark) : null;
}

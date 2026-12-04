// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Shirmail.Desktop.Icons;

namespace Shirmail.Desktop.Tests.Icons;

public sealed class IconFactoryTests
{
    [Fact]
    public void Every_icon_kind_has_a_glyph() =>
        Assert.All(Enum.GetValues<IconKind>(), k => Assert.True(IconFactory.Glyphs.ContainsKey(k), k.ToString()));

    [AvaloniaFact]
    public void Every_glyph_exists_in_the_embedded_font_awesome_free_font()
    {
        var missing = new List<IconKind>();
        foreach (var (kind, glyph) in IconFactory.Glyphs)
        {
            var weight = glyph.Style == IconStyle.Solid ? FontWeight.Black : FontWeight.Normal;
            var typeface = new Typeface(new FontFamily(IconFactory.FontFamilyUri), FontStyle.Normal, weight);
            if (!FontManager.Current.TryGetGlyphTypeface(typeface, out var glyphTypeface)
                || !glyphTypeface.FamilyName.Contains("Font Awesome", StringComparison.Ordinal)
                || glyphTypeface.CharacterToGlyphMap.TryGetGlyph(glyph.CodePoint, out var index) == false
                || index == 0)
            {
                missing.Add(kind);
            }
        }

        Assert.Empty(missing);
    }

    [AvaloniaFact]
    public void Created_icons_are_decorative_and_not_focusable()
    {
        var icon = IconFactory.Create(IconKind.Inbox, 24);
        Assert.False(icon.Focusable);
        Assert.False(icon.IsHitTestVisible);
        Assert.Equal(24, icon.FontSize);
        Assert.Contains("icon", icon.Classes);
    }
}

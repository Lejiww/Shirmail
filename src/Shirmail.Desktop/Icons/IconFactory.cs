// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Shirmail.Desktop.Icons;

/// <summary>
/// The single source of icons in Shirmail, backed by the embedded Font Awesome Free 7 fonts
/// (OFL 1.1). Icons inherit the foreground colour of their parent, so they follow the theme.
/// </summary>
public static class IconFactory
{
    public const string FontFamilyUri = "avares://Shirmail.Desktop/Assets/Fonts#Font Awesome 7 Free";
    private static readonly Lazy<FontFamily> Family = new(() => new FontFamily(FontFamilyUri));

    internal static readonly IReadOnlyDictionary<IconKind, IconGlyph> Glyphs = new Dictionary<IconKind, IconGlyph>
    {
        [IconKind.Menu] = new(0xf0c9, IconStyle.Solid),
        [IconKind.Search] = new(0xf002, IconStyle.Solid),
        [IconKind.Filter] = new(0xf1de, IconStyle.Solid),
        [IconKind.Apps] = new(0xf00a, IconStyle.Solid),
        [IconKind.Settings] = new(0xf013, IconStyle.Solid),
        [IconKind.Compose] = new(0xf304, IconStyle.Solid),
        [IconKind.Inbox] = new(0xf01c, IconStyle.Solid),
        [IconKind.Star] = new(0xf005, IconStyle.Solid),
        [IconKind.StarOutline] = new(0xf005, IconStyle.Regular),
        [IconKind.Snoozed] = new(0xf017, IconStyle.Regular),
        [IconKind.Sent] = new(0xf1d8, IconStyle.Solid),
        [IconKind.Draft] = new(0xf15b, IconStyle.Solid),
        [IconKind.Spam] = new(0xf06a, IconStyle.Solid),
        [IconKind.Trash] = new(0xf2ed, IconStyle.Solid),
        [IconKind.Folder] = new(0xf07b, IconStyle.Solid),
        [IconKind.FolderOutline] = new(0xf07b, IconStyle.Regular),
        [IconKind.Label] = new(0xf02b, IconStyle.Solid),
        [IconKind.Add] = new(0x2b, IconStyle.Solid),
        [IconKind.Back] = new(0xf060, IconStyle.Solid),
        [IconKind.Archive] = new(0xf187, IconStyle.Solid),
        [IconKind.MarkUnread] = new(0xf2b6, IconStyle.Solid),
        [IconKind.MarkRead] = new(0xf0e0, IconStyle.Regular),
        [IconKind.Move] = new(0xf07c, IconStyle.Solid),
        [IconKind.More] = new(0xf142, IconStyle.Solid),
        [IconKind.Attachment] = new(0xf0c6, IconStyle.Solid),
        [IconKind.Previous] = new(0xf053, IconStyle.Solid),
        [IconKind.Next] = new(0xf054, IconStyle.Solid),
        [IconKind.Expand] = new(0xf078, IconStyle.Solid),
        [IconKind.Download] = new(0xf019, IconStyle.Solid),
        [IconKind.File] = new(0xf15b, IconStyle.Regular),
        [IconKind.FilePdf] = new(0xf1c1, IconStyle.Solid),
        [IconKind.FileImage] = new(0xf1c5, IconStyle.Solid),
        [IconKind.Reply] = new(0xf3e5, IconStyle.Solid),
        [IconKind.ReplyAll] = new(0xf122, IconStyle.Solid),
        [IconKind.Forward] = new(0xf064, IconStyle.Solid),
        [IconKind.SelectNone] = new(0xf0c8, IconStyle.Regular),
        [IconKind.SelectAll] = new(0xf14a, IconStyle.Solid),
        [IconKind.Refresh] = new(0xf2f9, IconStyle.Solid),
        [IconKind.Close] = new(0xf00d, IconStyle.Solid),
        [IconKind.Success] = new(0xf058, IconStyle.Solid),
        [IconKind.Warning] = new(0xf071, IconStyle.Solid),
        [IconKind.Error] = new(0xf06a, IconStyle.Solid),
        [IconKind.Info] = new(0xf05a, IconStyle.Solid),
        [IconKind.Server] = new(0xf233, IconStyle.Solid),
        [IconKind.Lock] = new(0xf023, IconStyle.Solid),
        [IconKind.Show] = new(0xf06e, IconStyle.Regular),
        [IconKind.Hide] = new(0xf070, IconStyle.Regular),
        [IconKind.Language] = new(0xf1ab, IconStyle.Solid),
        [IconKind.ThemeLight] = new(0xf185, IconStyle.Solid),
        [IconKind.ThemeDark] = new(0xf186, IconStyle.Solid),
        [IconKind.ThemeSystem] = new(0xf042, IconStyle.Solid),
        [IconKind.User] = new(0xf007, IconStyle.Solid),
        [IconKind.Offline] = new(0xf1eb, IconStyle.Solid),
        [IconKind.Loading] = new(0xf1ce, IconStyle.Solid),
        [IconKind.Account] = new(0xf0e0, IconStyle.Solid),
        [IconKind.SignIn] = new(0xf2f6, IconStyle.Solid),
        [IconKind.OpenWindow] = new(0xf35d, IconStyle.Solid),
        [IconKind.Bold] = new(0xf032, IconStyle.Solid),
        [IconKind.Italic] = new(0xf033, IconStyle.Solid),
        [IconKind.Underline] = new(0xf0cd, IconStyle.Solid),
        [IconKind.Strikethrough] = new(0xf0cc, IconStyle.Solid),
        [IconKind.Heading] = new(0xf1dc, IconStyle.Solid),
        [IconKind.BulletList] = new(0xf0ca, IconStyle.Solid),
        [IconKind.NumberedList] = new(0xf0cb, IconStyle.Solid),
        [IconKind.Quote] = new(0xf10d, IconStyle.Solid),
        [IconKind.AlignLeft] = new(0xf036, IconStyle.Solid),
        [IconKind.AlignCenter] = new(0xf037, IconStyle.Solid),
        [IconKind.AlignRight] = new(0xf038, IconStyle.Solid),
        [IconKind.AlignJustify] = new(0xf039, IconStyle.Solid),
        [IconKind.Link] = new(0xf0c1, IconStyle.Solid),
        [IconKind.TextColor] = new(0xf031, IconStyle.Solid),
        [IconKind.Highlight] = new(0xf591, IconStyle.Solid),
        [IconKind.Table] = new(0xf0ce, IconStyle.Solid),
        [IconKind.HorizontalRule] = new(0xf7a4, IconStyle.Solid),
        [IconKind.ClearFormat] = new(0xf12d, IconStyle.Solid),
        [IconKind.Undo] = new(0xf2ea, IconStyle.Solid),
        [IconKind.Redo] = new(0xf01e, IconStyle.Solid),
        [IconKind.Image] = new(0xf03e, IconStyle.Solid),
        [IconKind.Tracker] = new(0xf21b, IconStyle.Solid),
        [IconKind.AllInboxes] = new(0xf674, IconStyle.Solid),
        [IconKind.Spinner] = new(0xf1ce, IconStyle.Solid),
        [IconKind.ArrowUp] = new(0xf062, IconStyle.Solid),
        [IconKind.ArrowDown] = new(0xf063, IconStyle.Solid),
        [IconKind.Calendar] = new(0xf133, IconStyle.Regular),
        [IconKind.Mail] = new(0xf0e0, IconStyle.Regular),
        [IconKind.Location] = new(0xf3c5, IconStyle.Solid),
        [IconKind.Repeat] = new(0xf363, IconStyle.Solid),
        [IconKind.Bell] = new(0xf0f3, IconStyle.Regular),
        [IconKind.People] = new(0xf0c0, IconStyle.Solid),
        [IconKind.Clock] = new(0xf017, IconStyle.Regular),
        [IconKind.Copy] = new(0xf0c5, IconStyle.Regular),
        [IconKind.Edit] = new(0xf304, IconStyle.Solid),
        [IconKind.Contact] = new(0xf2bb, IconStyle.Regular),
        [IconKind.Phone] = new(0xf095, IconStyle.Solid),
        [IconKind.Company] = new(0xf1ad, IconStyle.Regular),
        [IconKind.Shield] = new(0xf3ed, IconStyle.Solid),
        [IconKind.Upload] = new(0xf093, IconStyle.Solid),
        [IconKind.Check] = new(0xf00c, IconStyle.Solid),
        [IconKind.Code] = new(0xf121, IconStyle.Solid),
        [IconKind.Bolt] = new(0xf0e7, IconStyle.Solid),
        [IconKind.Assistant] = new(0xf544, IconStyle.Solid),
        [IconKind.Stacks] = new(0xf5fd, IconStyle.Solid),
        [IconKind.AtSign] = new(0x40, IconStyle.Solid),
        [IconKind.List] = new(0xf03a, IconStyle.Solid),
        [IconKind.Kinds] = new(0xf02c, IconStyle.Solid),
        [IconKind.Newsletter] = new(0xf1ea, IconStyle.Regular),
        [IconKind.Pin] = new(0xf08d, IconStyle.Solid),
        [IconKind.Play] = new(0xf04b, IconStyle.Solid),
        [IconKind.Key] = new(0xf084, IconStyle.Solid),
        [IconKind.Signature] = new(0xf5b7, IconStyle.Solid),
        [IconKind.Certificate] = new(0xf0a3, IconStyle.Solid),
        [IconKind.LockOpen] = new(0xf3c1, IconStyle.Solid),
        [IconKind.Keyboard] = new(0xf11c, IconStyle.Regular),
        [IconKind.Palette] = new(0xf53f, IconStyle.Solid),
        [IconKind.ZoomIn] = new(0xf00e, IconStyle.Solid),
        [IconKind.ZoomOut] = new(0xf010, IconStyle.Solid),
        [IconKind.FitImage] = new(0xf065, IconStyle.Solid),
        [IconKind.RotateRight] = new(0xf01e, IconStyle.Solid),
    };

    /// <summary>
    /// Creates an icon control. Without <paramref name="size"/>, the size comes from the theme
    /// (<c>TextBlock.icon</c> styles). Accessible names belong to the interactive parent.
    /// </summary>
    public static TextBlock Create(IconKind kind, double? size = null)
    {
        var block = new IconView
        {
            Kind = kind,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        };
        if (size is { } explicitSize)
        {
            block.FontSize = explicitSize;
        }

        return block;
    }

    /// <summary>Updates an existing icon control in place (used when an icon depends on state).</summary>
    public static void Apply(TextBlock target, IconKind kind)
    {
        ArgumentNullException.ThrowIfNull(target);
        var glyph = GetGlyph(kind);
        target.Text = glyph.Text;
        target.FontFamily = Family.Value;
        target.FontWeight = glyph.Style == IconStyle.Solid ? FontWeight.Black : FontWeight.Normal;
    }

    /// <summary>The icon as a text ready to be drawn, for controls that draw themselves (the message rows of a phone).</summary>
    public static TextLayout CreateLayout(IconKind kind, double size, IBrush brush)
    {
        var glyph = GetGlyph(kind);
        return new TextLayout(glyph.Text, new Typeface(Family.Value, FontStyle.Normal, glyph.Style == IconStyle.Solid ? FontWeight.Black : FontWeight.Normal), size, brush);
    }

    internal static IconGlyph GetGlyph(IconKind kind) =>
        Glyphs.TryGetValue(kind, out var glyph)
            ? glyph
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "No glyph registered for this icon.");
}

internal enum IconStyle
{
    Solid,
    Regular,
}

internal readonly record struct IconGlyph(int CodePoint, IconStyle Style)
{
    /// <summary>The glyph's text, made once (icons are applied on every row that shows one).</summary>
    public string Text { get; } = char.ConvertFromUtf32(CodePoint);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Shirmail.Desktop.Icons;

namespace Shirmail.Mobile.Controls;

/// <summary>
/// What every row of the message list shares: colours, fonts and sizes read once from the theme, and the places of
/// the parts of a row. Made again when the theme, its colours or the text size change.
/// </summary>
internal sealed class MessageRowLook
{
    public const double Left = 12;
    public const double Right = 8;
    public const double Top = 9;
    public const double Gap = 1;
    public const double AvatarToText = 11;
    public const double TextToMarks = 10;
    public const double TimeRight = 2;
    public const double MarkGap = 2;
    public const double DotSize = 7;
    public const double DotGap = 10;
    public const double DotGapWhenCut = 6;
    public const double AccountDotSize = 8;
    public const double AccountDotRight = 4;
    public const double HeadingTop = 8;
    public const double HeadingBottom = 6;
    public const double RowGap = 1;

    /// <summary>Height of a row on a phone, at least: room for a finger.</summary>
    private const double MinimumHeight = 64;

    private readonly Control _owner;
    private readonly Dictionary<string, IImmutableBrush?> _brushes = new(StringComparer.Ordinal);
    private readonly Dictionary<(IconKind, IBrush), TextLayout> _icons = [];

    public MessageRowLook(Control owner, FontFamily family)
    {
        _owner = owner;
        PixelScale = LayoutHelper.GetLayoutScale(owner);
        Regular = new Typeface(family);
        Medium = new Typeface(family, weight: FontWeight.Medium);
        SemiBold = new Typeface(family, weight: FontWeight.SemiBold);

        BodySize = Number("FontSize.Body");
        SecondarySize = Number("FontSize.Secondary");
        CaptionSize = Number("FontSize.Caption");
        HeadingSize = Number("FontSize.Badge");
        InitialSize = Number("FontSize.Avatar");
        IconSize = Number("Size.Icon.Small");
        IconBox = Math.Ceiling(IconSize * IconView.BoxRatio / 2) * 2;
        MarkBox = Number("Size.IconButton");
        Avatar = Number("Size.Avatar");
        Corner = _owner.TryFindResource("Radius.Control", _owner.ActualThemeVariant, out var radius) && radius is CornerRadius corner ? corner.TopLeft : 0;

        Primary = Brush("Brush.Text.Primary");
        Secondary = Brush("Brush.Text.Secondary");
        Accent = Brush("Brush.Selection.Accent");
        Selected = Brush("Brush.Selection");
        Pressed = Brush("Brush.Row.Pressed");
        Stripe = Brush("Brush.Accent.Gradient");
        IconBrush = Brush("Brush.Icon");
        Star = Brush("Brush.Star");
        CircleFill = Brush("Brush.Surface.App");
        Ticked = Brush("Brush.Primary");
        TickedMark = Brush("Brush.Primary.Foreground");

        (SenderHeight, SenderBaseline) = Line(SemiBold, BodySize);
        (SubjectHeight, SubjectBaseline) = Line(Medium, SecondarySize);
        (TimeHeight, TimeBaseline) = Line(Medium, CaptionSize);
        (HeadingHeight, HeadingBaseline) = Line(SemiBold, HeadingSize);
        Content = Math.Max(SenderHeight + Gap + SubjectHeight, Math.Max(Gap + TimeHeight + MarkBox, Gap + Avatar));
        BodyHeight = Math.Max(MinimumHeight, Top + Content + Top);
    }

    public double PixelScale { get; }

    public Typeface Regular { get; }

    public Typeface Medium { get; }

    public Typeface SemiBold { get; }

    public double BodySize { get; }

    public double SecondarySize { get; }

    public double CaptionSize { get; }

    public double HeadingSize { get; }

    public double InitialSize { get; }

    public double IconSize { get; }

    /// <summary>Width every icon takes, whatever its own.</summary>
    public double IconBox { get; }

    /// <summary>Side of the square the star is centred in (and pressed in).</summary>
    public double MarkBox { get; }

    public double Avatar { get; }

    public double Corner { get; }

    public IImmutableBrush? Primary { get; }

    public IImmutableBrush? Secondary { get; }

    public IImmutableBrush? Accent { get; }

    public IImmutableBrush? Selected { get; }

    public IImmutableBrush? Pressed { get; }

    public IImmutableBrush? Stripe { get; }

    public IImmutableBrush? IconBrush { get; }

    public IImmutableBrush? Star { get; }

    public IImmutableBrush? CircleFill { get; }

    public IImmutableBrush? Ticked { get; }

    public IImmutableBrush? TickedMark { get; }

    public double SenderHeight { get; }

    public double SenderBaseline { get; }

    public double SubjectHeight { get; }

    public double SubjectBaseline { get; }

    public double TimeHeight { get; }

    public double TimeBaseline { get; }

    public double HeadingHeight { get; }

    public double HeadingBaseline { get; }

    /// <summary>Height of what a row holds, between its margins.</summary>
    public double Content { get; }

    /// <summary>Height of a row, without a heading above it.</summary>
    public double BodyHeight { get; }

    /// <summary>Height a heading (a period, a sender…) adds above its row.</summary>
    public double HeadingRoom => HeadingTop + HeadingHeight + HeadingBottom;

    /// <summary>The colour of the theme under this name, or null.</summary>
    public IImmutableBrush? Brush(string key)
    {
        if (!_brushes.TryGetValue(key, out var brush))
        {
            brush = _owner.TryFindResource(key, _owner.ActualThemeVariant, out var value) ? (value as IBrush)?.ToImmutable() as IImmutableBrush : null;
            _brushes[key] = brush;
        }

        return brush;
    }

    public TextLayout Icon(IconKind kind, IBrush brush)
    {
        if (!_icons.TryGetValue((kind, brush), out var icon))
        {
            icon = IconFactory.CreateLayout(kind, IconSize, brush);
            _icons[(kind, brush)] = icon;
        }

        return icon;
    }

    /// <summary>The nearest whole pixel of the screen: texts and icons stay sharp.</summary>
    public double Snap(double value) => Math.Round(value * PixelScale) / PixelScale;

    private double Number(string key) =>
        _owner.TryFindResource(key, _owner.ActualThemeVariant, out var value) && value is double number
            ? number
            : throw new InvalidOperationException($"Size '{key}' not found in the theme.");

    private (double Height, double Baseline) Line(Typeface typeface, double size)
    {
        using var sample = new TextLayout("Ag", typeface, size);
        return (Math.Ceiling(sample.Height * PixelScale) / PixelScale, sample.Baseline);
    }
}

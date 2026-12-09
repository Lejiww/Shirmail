// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// A title that fits its room whatever the language or the name: at its size while it fits; otherwise its
/// font shrinks just enough, down to <see cref="MinFontSize"/>; a text still longer goes on two lines, and
/// only past them ends with an ellipsis. Styled as a <see cref="TextBlock"/> (its classes apply).
/// </summary>
public sealed class FitTextBlock : TextBlock
{
    public static readonly StyledProperty<double> PreferredFontSizeProperty =
        AvaloniaProperty.Register<FitTextBlock, double>(nameof(PreferredFontSize), double.NaN);

    public static readonly StyledProperty<double> MinFontSizeProperty =
        AvaloniaProperty.Register<FitTextBlock, double>(nameof(MinFontSize), double.NaN);

    /// <summary>The size of the text when it fits (by default, the size its style gives).</summary>
    public double PreferredFontSize
    {
        get => GetValue(PreferredFontSizeProperty);
        set => SetValue(PreferredFontSizeProperty, value);
    }

    /// <summary>The smallest size the text shrinks to (by default, 70 % of the preferred one).</summary>
    public double MinFontSize
    {
        get => GetValue(MinFontSizeProperty);
        set => SetValue(MinFontSizeProperty, value);
    }

    private const double DefaultMinRatio = 0.7;
    private const int MostLines = 2;

    private double _styled = double.NaN;
    private double _singleLineHeight = double.NaN;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == PreferredFontSizeProperty || change.Property == MinFontSizeProperty
            || change.Property == FontFamilyProperty || change.Property == FontWeightProperty)
        {
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Fit(availableSize.Width);
        return base.MeasureOverride(availableSize);
    }

    /// <summary>Chooses the size and the number of lines for <paramref name="room"/>; nothing changes once they are right.</summary>
    private void Fit(double room)
    {
        if (double.IsNaN(_styled))
        {
            // The size from the style, read before this control sets its own.
            _styled = FontSize;
            _singleLineHeight = LineHeight;
        }

        var preferred = double.IsNaN(PreferredFontSize) ? _styled : PreferredFontSize;
        var smallest = double.IsNaN(MinFontSize) ? Math.Round(preferred * DefaultMinRatio, 1) : Math.Min(MinFontSize, preferred);
        var size = preferred;
        var lines = 1;
        var room2 = room - Padding.Left - Padding.Right;
        if (!string.IsNullOrEmpty(Text) && double.IsFinite(room2) && room2 > 0)
        {
            var natural = NaturalWidth(preferred);
            if (natural > room2)
            {
                // Text width grows with its size: the size that fits, a little under to absorb rounding.
                size = Math.Max(smallest, Math.Floor(preferred * room2 / natural * 10) / 10);
                if (NaturalWidth(size) > room2)
                {
                    size = smallest;
                    lines = MostLines;
                }
            }
        }

        if (!FontSize.Equals(size))
        {
            SetCurrentValue(FontSizeProperty, size);
        }

        var wrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap;
        if (TextWrapping != wrapping)
        {
            SetCurrentValue(TextWrappingProperty, wrapping);
            SetCurrentValue(MaxLinesProperty, lines);
            // Two lines take the height of their own text; one keeps the height set for it.
            SetCurrentValue(LineHeightProperty, lines > 1 ? double.NaN : _singleLineHeight);
        }
    }

    private double NaturalWidth(double size)
    {
        using var layout = new TextLayout(Text, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), size, Foreground);
        return layout.WidthIncludingTrailingWhitespace;
    }
}

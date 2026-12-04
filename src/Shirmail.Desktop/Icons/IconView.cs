// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;

namespace Shirmail.Desktop.Icons;

/// <summary>
/// Icon whose kind is data-bound (<c>&lt;ui:IconView Kind="{Binding Icon}" /&gt;</c>). Rendering is
/// delegated to <see cref="IconFactory"/>, which stays the only source of glyphs.
/// </summary>
public sealed class IconView : TextBlock
{
    public static readonly StyledProperty<IconKind> KindProperty =
        AvaloniaProperty.Register<IconView, IconKind>(nameof(Kind));

    public IconView()
    {
        Classes.Add("icon");
        Focusable = false;
        IsHitTestVisible = false;
        TextAlignment = Avalonia.Media.TextAlignment.Center;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(this, Avalonia.Automation.AccessibilityView.Raw);
        IconFactory.Apply(this, Kind);
    }

    public IconKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>Width of the icon box relative to the font size (the icon font's "fixed width" convention, see IconFactory).</summary>
    public const double BoxRatio = 1.25;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <summary>
    /// Every icon takes the same width for a given size, whatever the glyph's own advance, so
    /// columns of different icons line up (unless the layout sets an explicit width). The box is a
    /// whole, even number of pixels: centred in a button of even size (32, 28, 24…), the glyph then
    /// falls exactly in the middle instead of half a pixel aside.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        var desired = base.MeasureOverride(availableSize);
        return new Size(EvenBox(Math.Max(desired.Width, FontSize * BoxRatio)), desired.Height);
    }

    internal static double EvenBox(double width) => Math.Ceiling(width / 2) * 2;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KindProperty)
        {
            IconFactory.Apply(this, Kind);
        }
    }
}

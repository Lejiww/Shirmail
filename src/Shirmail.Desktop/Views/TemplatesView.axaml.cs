// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;

namespace Shirmail.Desktop.Views;

public sealed partial class TemplatesView : UserControl
{
    /// <summary>Widest the page gets; it shrinks with a narrow window (the editor's own window).</summary>
    private const double MaxCardWidth = 860;

    /// <summary>Tallest the page gets; in a short window the fields scroll and the actions stay in view.</summary>
    private const double MaxCardHeight = 720;

    public TemplatesView()
    {
        InitializeComponent();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // The page host already keeps its margin around the card.
        DialogFit.Set(TemplatesCard, WidthProperty, DialogFit.Length(availableSize.Width, MaxCardWidth, margin: 0));
        DialogFit.Set(TemplatesCard, MaxHeightProperty, DialogFit.Length(availableSize.Height, MaxCardHeight, margin: 0));
        return base.MeasureOverride(availableSize);
    }
}

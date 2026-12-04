// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;

namespace Shirmail.Desktop.Views;

/// <summary>Our own title bar for the secondary windows; on macOS the system buttons stay on its left.</summary>
public sealed partial class WindowBar : UserControl
{
    public WindowBar()
    {
        InitializeComponent();
        if (OperatingSystem.IsMacOS())
        {
            BarTitle.Margin = new Thickness(MacTitleInset(), 0, 0, 0);
        }
    }

    /// <summary>Where a window's title starts on macOS, after the system's own window buttons (token <c>Width.MacWindowButtons</c>).</summary>
    internal static double MacTitleInset() =>
        Avalonia.Application.Current?.TryGetResource("Width.MacWindowButtons", null, out var value) == true && value is double inset ? inset : 0;
}

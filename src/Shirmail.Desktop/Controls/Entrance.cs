// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// The fade with which a dialog, or a page inside it, comes into sight. Over a window it tells where the dialog comes
/// from; a page that fills the screen of a phone only looks late with it.
/// </summary>
public static class Entrance
{
    /// <summary>Class of what is there at once: the styles of the entrances leave it out.</summary>
    public const string Still = "still";

    private static readonly string[] Animated = ["dialogCard", "page"];

    /// <summary>Everything in <paramref name="page"/> that would fade in is there at once.</summary>
    public static void Skip(Control page)
    {
        ArgumentNullException.ThrowIfNull(page);
        foreach (var part in page.GetSelfAndLogicalDescendants().OfType<Control>().Where(c => Animated.Any(c.Classes.Contains)))
        {
            part.Classes.Add(Still);
        }
    }
}

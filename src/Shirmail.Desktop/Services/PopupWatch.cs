// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls.Primitives;

namespace Shirmail.Desktop.Services;

/// <summary>
/// Whether a popup of the application is open (a drop-down list, a menu, a flyout, suggestions). A native view
/// that paints over the application (the web view of a phone) steps aside while one is.
/// </summary>
public static class PopupWatch
{
    private static readonly HashSet<Popup> Open = [];
    private static bool _watching;

    /// <summary>A popup opened or closed.</summary>
    public static event EventHandler? Changed
    {
        add
        {
            Watch();
            ChangedHandlers += value;
        }

        remove => ChangedHandlers -= value;
    }

    private static event EventHandler? ChangedHandlers;

    public static bool AnyOpen => Open.Count > 0;

    private static void Watch()
    {
        if (_watching)
        {
            return;
        }

        _watching = true;
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, e) =>
        {
            var changed = e.NewValue is true ? Open.Add(popup) : Open.Remove(popup);
            if (changed)
            {
                ChangedHandlers?.Invoke(null, EventArgs.Empty);
            }
        });
    }
}

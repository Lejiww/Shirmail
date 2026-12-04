// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Preferences;

/// <summary>Where the context menu of the notification-area icon was asked for, in screen pixels.</summary>
public sealed class TrayMenuRequestedEventArgs(int x, int y) : EventArgs
{
    public int X { get; } = x;

    public int Y { get; } = y;
}

/// <summary>
/// The application's icon in the system notification area, where the platform provides one that the
/// presentation cannot draw itself (Windows: the same icon carries the desktop notifications).
/// Events are raised on the UI thread.
/// </summary>
public interface ISystemTray
{
    /// <summary>Shows the icon, or updates its tooltip.</summary>
    void ShowIcon(string tooltip);

    /// <summary>Removes the icon (application exit).</summary>
    void HideIcon();

    /// <summary>The icon was clicked: the main window should come back.</summary>
    event EventHandler? Activated;

    /// <summary>The icon was right-clicked: its menu should open at the given point.</summary>
    event EventHandler<TrayMenuRequestedEventArgs>? MenuRequested;
}

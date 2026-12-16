// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Preferences;

/// <summary>
/// Port to the operating system notification area. Best effort: failures are swallowed by the
/// implementation (a notification must never break mail handling). Callers decide what text is
/// shown; by default no sender or subject is exposed (lock screens, screen sharing).
/// </summary>
public interface IDesktopNotifier
{
    /// <summary>Shows a notification; <paramref name="clicked"/> runs (on the UI thread) when the user presses it, where the system tells.</summary>
    void Show(string title, string body, Action? clicked = null);

    /// <summary>
    /// Shows a notification that opens something of Shirmail, named by <paramref name="route"/> (a text the caller
    /// writes and reads back). A system that may have to start the application again to open it (a phone) keeps the
    /// route with the notification; elsewhere <paramref name="clicked"/> runs, as for any notification.
    /// </summary>
    void Show(string title, string body, string route, Action? clicked) => Show(title, body, clicked);
}

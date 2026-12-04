// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Preferences;

/// <summary>
/// Launching Shirmail when the user's session opens. The operating system holds the registration: it is
/// read from there each time, never copied into the preferences, so that a change made outside Shirmail
/// (the system's own list of startup applications) is seen.
/// </summary>
public interface IStartupRegistration
{
    /// <summary>The platform and this copy of Shirmail allow the registration.</summary>
    bool IsSupported { get; }

    /// <summary>Shirmail is launched when the session opens.</summary>
    bool IsEnabled { get; }

    /// <summary>Registers or removes the launch. False when the system refused.</summary>
    bool TrySetEnabled(bool enabled);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.Services;

/// <summary>The preferences currently in effect for this run of the application.</summary>
public sealed class PreferencesSession
{
    public PreferencesSession(UserPreferences initial)
    {
        ArgumentNullException.ThrowIfNull(initial);
        Current = initial.Normalize();
    }

    public UserPreferences Current
    {
        get => _current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _current = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private UserPreferences _current = new();

    /// <summary>Raised after every change, so that views apply it without a restart.</summary>
    public event EventHandler? Changed;
}

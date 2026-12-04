// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Preferences;

/// <summary>Persists <see cref="UserPreferences"/>. Must never be used for secrets.</summary>
public interface IPreferencesStore
{
    /// <summary>Loads preferences; returns defaults when none are stored or the stored data is unreadable.</summary>
    Task<UserPreferences> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(UserPreferences preferences, CancellationToken cancellationToken);
}

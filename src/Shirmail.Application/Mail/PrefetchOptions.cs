// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Preferences;

namespace Shirmail.Application.Mail;

/// <summary>How messages are downloaded ahead (user settings).</summary>
/// <param name="Count">Newest messages of a folder whose content is downloaded, when not cached yet.</param>
/// <param name="MaxSize">Larger messages, in bytes, are only downloaded when opened.</param>
/// <param name="Parallelism">
/// Messages downloaded at the same time: each takes a connection, and one kept connection
/// (<see cref="MailAccess.MaxIdleSessions"/>) stays free for the message the user opens.
/// </param>
public sealed record PrefetchOptions(int Count, long MaxSize, int Parallelism)
{
    /// <summary>The defaults of a new installation.</summary>
    public static PrefetchOptions Default { get; } = From(new UserPreferences());

    public static PrefetchOptions From(UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var normalized = preferences.Normalize();
        return new PrefetchOptions(normalized.DownloadAheadCount, normalized.DownloadAheadMaxSizeKb * 1024L, normalized.DownloadAheadParallelism);
    }
}

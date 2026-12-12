// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Preferences;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>
/// The senders whose remote images load without asking. A sender is on the list only because the user put it
/// there, one address at a time, and the list alone loads nothing: each message must also prove that it comes
/// from that sender's domain (DMARC passed), since a sender's address is trivial to forge.
/// </summary>
public static class ImageTrust
{
    /// <summary>No list of this kind is longer in practice: beyond it, the oldest entries are dropped.</summary>
    public const int MaxSenders = 500;

    public static string? Normalize(string? address)
    {
        var text = address?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(text) || text.Length > 320 || text.IndexOf('@', StringComparison.Ordinal) is <= 0 || text.EndsWith('@') || text.Any(char.IsWhiteSpace)
            ? null
            : text;
    }

    public static bool IsTrusted(UserPreferences preferences, string? address)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return Normalize(address) is { } wanted && preferences.ImageSenders.Contains(wanted, StringComparer.Ordinal);
    }

    /// <summary>
    /// The message proves it comes from the domain of <paramref name="address"/>: its receiving server recorded
    /// DMARC as passed, for that very domain.
    /// </summary>
    public static bool IsProven(OriginReport? origin, string? address)
    {
        if (origin is null || Normalize(address) is not { } wanted || origin.Dmarc.Verdict != AuthVerdict.Pass)
        {
            return false;
        }

        var domain = wanted[(wanted.IndexOf('@', StringComparison.Ordinal) + 1)..];
        return string.Equals(origin.FromDomain?.Trim().TrimEnd('.'), domain, StringComparison.OrdinalIgnoreCase);
    }

    public static UserPreferences With(UserPreferences preferences, string address)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return Normalize(address) is { } added && !preferences.ImageSenders.Contains(added, StringComparer.Ordinal)
            ? preferences with { ImageSenders = [.. preferences.ImageSenders, added] }
            : preferences;
    }

    public static UserPreferences Without(UserPreferences preferences, string address)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var removed = Normalize(address);
        return preferences with { ImageSenders = [.. preferences.ImageSenders.Where(a => !string.Equals(a, removed, StringComparison.Ordinal))] };
    }

    /// <summary>The list as it is kept: valid addresses, lower case, each once, the most recent last.</summary>
    public static IReadOnlyList<string> Clean(IReadOnlyList<string>? senders)
    {
        var kept = (senders ?? []).Select(Normalize).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return kept.Count > MaxSenders ? kept.GetRange(kept.Count - MaxSenders, MaxSenders) : kept;
    }
}

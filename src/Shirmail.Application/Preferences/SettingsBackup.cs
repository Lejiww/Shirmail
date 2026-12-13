// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shirmail.Application.Preferences;

/// <summary>
/// The settings of the application as a file the user keeps or carries to another computer. It holds the
/// preferences only: no account, no password, no token and no message. A file read back is untrusted: bounded,
/// checked for its marker, and its values brought back within their limits.
/// </summary>
public static class SettingsBackup
{
    /// <summary>The marker of a settings file, and the version of its format.</summary>
    public const string Marker = "settings";

    public const int Format = 1;

    /// <summary>A settings file is small: anything larger is not one.</summary>
    public const int MaxBytes = 64 * 1024;

    public const string FileExtension = ".shirmail-settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The name proposed for the file saved on a day.</summary>
    public static string FileName(DateTimeOffset now) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"shirmail-{now:yyyy-MM-dd}{FileExtension}");

    /// <summary>The preferences as the bytes of a settings file.</summary>
    public static byte[] Write(UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        // The file names no account: the limits set per account stay on this device.
        return JsonSerializer.SerializeToUtf8Bytes(new Envelope(Marker, Format, preferences.Normalize() with { AssistantAccountLimits = [] }), JsonOptions);
    }

    /// <summary>
    /// The preferences of a settings file, or null when the bytes are not one (too large, not JSON, another
    /// marker, a newer format). What belongs to this device (the layout of its window, hints already shown) is
    /// taken from <paramref name="current"/>.
    /// </summary>
    public static UserPreferences? Read(ReadOnlySpan<byte> content, UserPreferences current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (content.IsEmpty || content.Length > MaxBytes)
        {
            return null;
        }

        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(content, JsonOptions);
            if (envelope is not { Shirmail: Marker, Format: >= 1 and <= Format, Preferences: { } read })
            {
                return null;
            }

            return (read with
            {
                NavigationCollapsed = current.NavigationCollapsed,
                MessageListWidth = current.MessageListWidth,
                TrayHintShown = current.TrayHintShown,
                AssistantAccountLimits = current.AssistantAccountLimits,
            }).Normalize();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Envelope(string? Shirmail, int Format, UserPreferences? Preferences);
}

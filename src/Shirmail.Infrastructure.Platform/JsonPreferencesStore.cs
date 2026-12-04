// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Preferences;

namespace Shirmail.Infrastructure.Platform;

/// <summary>
/// Stores preferences as a small JSON file, written atomically: to a temporary file of its own, then moved over
/// the previous file. Saves follow each other (Windows refuses to replace a file that another move is replacing).
/// </summary>
public sealed partial class JsonPreferencesStore : IPreferencesStore, IDisposable
{
    private const int MaxFileBytes = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly AppDataPaths _paths;
    private readonly ILogger<JsonPreferencesStore> _logger;
    private readonly SemaphoreSlim _saving = new(1, 1);

    public JsonPreferencesStore(AppDataPaths paths, ILogger<JsonPreferencesStore> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    public async Task<UserPreferences> LoadAsync(CancellationToken cancellationToken)
    {
        var file = new FileInfo(_paths.PreferencesFile);
        if (!file.Exists)
        {
            return new UserPreferences();
        }

        if (file.Length > MaxFileBytes)
        {
            LogUnreadable("file too large");
            return new UserPreferences();
        }

        try
        {
            var stream = file.OpenRead();
            await using var streamScope = stream.ConfigureAwait(false);
            var loaded = await JsonSerializer.DeserializeAsync<UserPreferences>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            return (loaded ?? new UserPreferences()).Normalize();
        }
        catch (JsonException)
        {
            LogUnreadable("invalid JSON");
            return new UserPreferences();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var type = ex.GetType().Name;
            LogUnreadable(type);
            return new UserPreferences();
        }
    }

    public async Task SaveAsync(UserPreferences preferences, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        Directory.CreateDirectory(_paths.Root);
        var target = _paths.PreferencesFile;
        var temp = $"{target}.{Guid.NewGuid():N}.tmp";
        await _saving.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using (stream.ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(stream, preferences.Normalize(), JsonOptions, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            File.Delete(temp); // nothing left behind when the save failed (no error when it was moved)
            _saving.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preferences file ignored ({Reason}); defaults are used")]
    private partial void LogUnreadable(string reason);

    public void Dispose() => _saving.Dispose();
}

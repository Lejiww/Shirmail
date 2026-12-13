// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;

namespace Shirmail.Desktop.Localization;

/// <summary>
/// Discovers language files: first the directories shipped with the application, then user
/// directories whose files override shipped entries key by key. No language is hard-coded.
/// </summary>
public sealed partial class LanguageCatalog
{
    public const string ReferenceLanguage = "en";

    private readonly IReadOnlyList<string> _directories;
    private readonly ILogger<LanguageCatalog> _logger;

    public LanguageCatalog(IReadOnlyList<string> directories, ILogger<LanguageCatalog> logger)
    {
        _directories = directories;
        _logger = logger;
    }

    /// <summary>The folder where the user adds or overrides translations: the last one searched.</summary>
    public string? UserDirectory => _directories.Count > 0 ? _directories[^1] : null;

    /// <summary>Creates the user's folder if needed and returns it, or null when there is none or it cannot be made.</summary>
    public string? EnsureUserDirectory()
    {
        if (UserDirectory is not { } directory)
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(directory);
            return directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogFolderFailed(ex.GetType().Name);
            return null;
        }
    }

    public IReadOnlyDictionary<string, LanguageFile> Discover()
    {
        var languages = new Dictionary<string, LanguageFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in _directories)
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
            {
                var code = Path.GetFileNameWithoutExtension(path);
                var file = TryLoad(path, code);
                if (file is null)
                {
                    continue;
                }

                languages[code] = languages.TryGetValue(code, out var existing) ? existing.MergeWith(file) : file;
            }
        }

        if (!languages.ContainsKey(ReferenceLanguage))
        {
            LogReferenceMissing();
        }

        return languages;
    }

    private LanguageFile? TryLoad(string path, string code)
    {
        var fileName = Path.GetFileName(path);
        try
        {
            // A link in the user's folder could point anywhere (a device, a huge file): only plain files are read.
            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
            {
                LogIgnored(fileName, "symbolic link");
                return null;
            }

            // Bounded by what is read, not by what the file claims: one byte past the limit is enough to refuse it.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var content = new byte[LanguageFile.MaxBytes + 1];
            var length = 0;
            int read;
            while (length < content.Length && (read = stream.Read(content, length, content.Length - length)) > 0)
            {
                length += read;
            }

            if (length > LanguageFile.MaxBytes)
            {
                LogIgnored(fileName, "file too large");
                return null;
            }

            var file = LanguageFile.TryParse(content.AsSpan(0, length).ToArray(), code, out var error);
            if (file is null)
            {
                LogIgnored(fileName, error ?? "invalid");
            }

            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogIgnored(fileName, ex.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Language file {FileName} ignored: {Reason}")]
    private partial void LogIgnored(string fileName, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "User languages folder could not be created: {Reason}")]
    private partial void LogFolderFailed(string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Reference language file en.json was not found; keys will be displayed")]
    private partial void LogReferenceMissing();
}

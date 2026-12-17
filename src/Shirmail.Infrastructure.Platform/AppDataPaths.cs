// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Infrastructure.Platform;

/// <summary>Per-user data locations of Shirmail on the current OS.</summary>
public sealed class AppDataPaths
{
    public AppDataPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = root;
    }

    /// <summary>%APPDATA%\Shirmail, ~/.config/Shirmail or ~/Library/Application Support/Shirmail.</summary>
    public static AppDataPaths ForCurrentUser() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "Shirmail"));

    public string Root { get; }

    public string PreferencesFile => Path.Combine(Root, "preferences.json");

    public string LanguagesDirectory => Path.Combine(Root, "languages");

    public string DatabaseFile => Path.Combine(Root, "shirmail.db");

    public string LogsDirectory => Path.Combine(Root, "logs");

    /// <summary>Pictures of the accounts: photos, icons of domains, images chosen by the user.</summary>
    public string PicturesDirectory => Path.Combine(Root, "pictures");

    /// <summary>S/MIME certificates; private keys there are encrypted with a key held by the credential store.</summary>
    public string SmimeDirectory => Path.Combine(Root, "smime");
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.Services;

/// <summary>A folder only the user can enter, for files of their mail written to disk (attachment previews).</summary>
internal static class PrivateDirectory
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// Creates <paramref name="path"/> (and its missing parents) readable by the user alone (0700 outside Windows),
    /// or checks an existing one: a symbolic link is refused (someone else could point it anywhere), and the rights
    /// of a folder of ours that are wider are narrowed. Returns the full path.
    /// </summary>
    /// <exception cref="IOException">The folder is a link, or cannot be made private.</exception>
    public static string Ensure(string path)
    {
        var full = Path.GetFullPath(path);
        var info = new DirectoryInfo(full);
        if (info.Exists)
        {
            if (info.LinkTarget is not null)
            {
                throw new IOException("A private folder is a symbolic link; it is not used.");
            }

            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(full) & ~OwnerOnly) != 0)
            {
                File.SetUnixFileMode(full, OwnerOnly);
            }

            return full;
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(full);
        }
        else
        {
            Directory.CreateDirectory(full, OwnerOnly);
        }

        return full;
    }
}

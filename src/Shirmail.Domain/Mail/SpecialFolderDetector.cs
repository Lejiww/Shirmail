// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Mail;

/// <summary>
/// Fallback detection of folder roles from their names when the server does not advertise
/// SPECIAL-USE (RFC 6154). Server attributes always take precedence.
/// </summary>
public static class SpecialFolderDetector
{
    private static readonly Dictionary<string, SpecialFolder> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["INBOX"] = SpecialFolder.Inbox,
        ["Sent"] = SpecialFolder.Sent,
        ["Sent Items"] = SpecialFolder.Sent,
        ["Sent Messages"] = SpecialFolder.Sent,
        ["Sent Mail"] = SpecialFolder.Sent,
        ["Envoyés"] = SpecialFolder.Sent,
        ["Éléments envoyés"] = SpecialFolder.Sent,
        ["Drafts"] = SpecialFolder.Drafts,
        ["Draft"] = SpecialFolder.Drafts,
        ["Brouillons"] = SpecialFolder.Drafts,
        ["Junk"] = SpecialFolder.Junk,
        ["Junk E-mail"] = SpecialFolder.Junk,
        ["Junk Email"] = SpecialFolder.Junk,
        ["Spam"] = SpecialFolder.Junk,
        ["Courrier indésirable"] = SpecialFolder.Junk,
        ["Trash"] = SpecialFolder.Trash,
        ["Deleted Items"] = SpecialFolder.Trash,
        ["Deleted Messages"] = SpecialFolder.Trash,
        ["Bin"] = SpecialFolder.Trash,
        ["Corbeille"] = SpecialFolder.Trash,
        ["Éléments supprimés"] = SpecialFolder.Trash,
        ["Archive"] = SpecialFolder.Archive,
        ["Archives"] = SpecialFolder.Archive,
        ["All Mail"] = SpecialFolder.All,
        ["Starred"] = SpecialFolder.Flagged,
        ["Flagged"] = SpecialFolder.Flagged,
    };

    /// <summary>Resolves the role of a folder by its full path and leaf name.</summary>
    public static SpecialFolder Detect(string path, string name)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(name);
        if (path.Equals("INBOX", StringComparison.OrdinalIgnoreCase))
        {
            return SpecialFolder.Inbox;
        }

        return KnownNames.TryGetValue(name, out var role) && role != SpecialFolder.Inbox ? role : SpecialFolder.None;
    }

    /// <summary>
    /// Keeps one folder per role (INBOX aside): a server may advertise a role on several folders, and a name may
    /// match nested folders too ("Projects/Archive"). The folder the server advertises wins over one recognized
    /// by its name, then the shallowest, then the first listed; the others become ordinary folders.
    /// </summary>
    /// <param name="folders">Each folder's path, hierarchy delimiter, role and whether the server advertised it.</param>
    public static IReadOnlyList<SpecialFolder> OnePerRole(IReadOnlyList<(string Path, char? Delimiter, SpecialFolder Role, bool Advertised)> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var roles = folders.Select(f => f.Role).ToArray();
        var winners = folders
            .Select((f, index) => (f, index))
            .Where(x => x.f.Role is not (SpecialFolder.None or SpecialFolder.Inbox))
            .GroupBy(x => x.f.Role)
            .Select(g => g.OrderByDescending(x => x.f.Advertised).ThenBy(x => Depth(x.f.Path, x.f.Delimiter)).ThenBy(x => x.index).First().index)
            .ToHashSet();
        for (var i = 0; i < roles.Length; i++)
        {
            if (roles[i] is not (SpecialFolder.None or SpecialFolder.Inbox) && !winners.Contains(i))
            {
                roles[i] = SpecialFolder.None;
            }
        }

        return roles;
    }

    private static int Depth(string path, char? delimiter) => delimiter is { } d ? path.Count(c => c == d) : 0;
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Mail;

/// <summary>A folder placed in the hierarchy of its account (IMAP paths and hierarchy delimiter).</summary>
/// <param name="Folder">The folder.</param>
/// <param name="Parent">Closest ancestor present in the list (none for a top-level folder).</param>
/// <param name="Depth">Number of ancestors present in the list.</param>
/// <param name="Label">Name under its parent: the last segment, or the path below the closest ancestor known.</param>
/// <param name="Children">Direct children, in display order.</param>
public sealed record FolderNode(MailFolder Folder, MailFolder? Parent, int Depth, string Label, IReadOnlyList<MailFolder> Children);

/// <summary>
/// The tree of an account's folders, built from their paths: "Banque/CIC" is under "Banque", "INBOX.Clients" under
/// INBOX. A folder whose parent is missing from the list (a server that hides it, a "[Gmail]" container) hangs
/// from its closest known ancestor, or from the top.
/// </summary>
public static class FolderTree
{
    /// <summary>Path of the parent of <paramref name="path"/>, or null at the top of the hierarchy.</summary>
    public static string? ParentPath(string path, char? delimiter)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (delimiter is not { } d)
        {
            return null;
        }

        var index = path.LastIndexOf(d);
        return index <= 0 ? null : path[..index];
    }

    /// <summary>Path of a child named <paramref name="name"/> of <paramref name="parentPath"/>.</summary>
    public static string ChildPath(string? parentPath, string name, char? delimiter) =>
        parentPath is null || delimiter is null ? name : $"{parentPath}{delimiter}{name}";

    /// <summary><paramref name="folder"/> is <paramref name="ancestor"/> itself or lies somewhere below it.</summary>
    public static bool IsWithin(MailFolder folder, MailFolder ancestor)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(ancestor);
        return folder.AccountId == ancestor.AccountId
            && (folder.Path == ancestor.Path
                || (ancestor.Delimiter is { } d && folder.Path.StartsWith(ancestor.Path + d, StringComparison.Ordinal)));
    }

    /// <summary>The folder and everything below it, deepest first (the order in which they can be deleted).</summary>
    public static IReadOnlyList<MailFolder> SubtreeDeepestFirst(IReadOnlyList<MailFolder> folders, MailFolder root)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return [.. folders.Where(f => IsWithin(f, root)).OrderByDescending(f => f.Path.Length).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    /// <summary>Every folder with its place in the tree, parents before their children, siblings in the given order.</summary>
    public static IReadOnlyList<FolderNode> Build(IReadOnlyList<MailFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var byPath = new Dictionary<string, MailFolder>(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            byPath.TryAdd(folder.Path, folder);
        }

        var parents = new Dictionary<FolderId, MailFolder?>();
        var children = folders.ToDictionary(f => f.Id, _ => new List<MailFolder>());
        foreach (var folder in folders)
        {
            var parent = ClosestAncestor(folder, byPath);
            parents[folder.Id] = parent;
            if (parent is not null)
            {
                children[parent.Id].Add(folder);
            }
        }

        var result = new List<FolderNode>(folders.Count);
        var placed = new HashSet<FolderId>();
        void Visit(MailFolder folder, int depth)
        {
            if (!placed.Add(folder.Id))
            {
                return;
            }

            var parent = parents[folder.Id];
            result.Add(new FolderNode(folder, parent, depth, LabelOf(folder, parent), children[folder.Id]));
            foreach (var child in children[folder.Id])
            {
                Visit(child, depth + 1);
            }
        }

        foreach (var folder in folders.Where(f => parents[f.Id] is null))
        {
            Visit(folder, 0);
        }

        return result;
    }

    private static MailFolder? ClosestAncestor(MailFolder folder, Dictionary<string, MailFolder> byPath)
    {
        var path = ParentPath(folder.Path, folder.Delimiter);
        while (path is not null)
        {
            if (byPath.TryGetValue(path, out var found))
            {
                return found;
            }

            path = ParentPath(path, folder.Delimiter);
        }

        return null;
    }

    private static string LabelOf(MailFolder folder, MailFolder? parent)
    {
        if (parent is null || folder.Delimiter is not { } d)
        {
            // A top-level folder keeps its server name (the last segment).
            return folder.Name.Length > 0 && folder.Delimiter is { } delimiter && folder.Name.Contains(delimiter, StringComparison.Ordinal)
                ? folder.Name[(folder.Name.LastIndexOf(delimiter) + 1)..]
                : folder.Name;
        }

        // Below a known ancestor: the path in between (one segment when the direct parent is listed).
        return folder.Path[(parent.Path.Length + 1)..].Replace(d.ToString(), " / ", StringComparison.Ordinal);
    }
}

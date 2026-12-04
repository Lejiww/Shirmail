// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Place of a folder row in the navigation tree.</summary>
/// <param name="Depth">Level below its section's top (0: at the top).</param>
/// <param name="HasChildren">Subfolders are listed below it (it shows a chevron).</param>
/// <param name="Label">Name under its parent.</param>
/// <param name="Parent">The row it hangs from, if any.</param>
/// <param name="FullLabel">Name with its parents ("Banque › CIC").</param>
public sealed record FolderPlacement(int Depth, bool HasChildren, string Label, FolderId? Parent, string FullLabel);

/// <summary>
/// Lays an account's folders out for the navigation: the special folders first (Inbox, Sent…), each followed by its
/// own subfolders ("INBOX.Clients" under Inbox), then the user's folders as a tree. Every folder is listed once.
/// </summary>
public static class FolderLayout
{

    public sealed record Entry(MailFolder Folder, int Position, FolderPlacement Placement, int SubfoldersCount);

    public static (IReadOnlyList<Entry> System, IReadOnlyList<Entry> User) Arrange(IReadOnlyList<MailFolder> folders, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(localizer);
        var nodes = FolderTree.Build(folders).ToDictionary(n => n.Folder.Id);
        var system = new List<Entry>();
        var user = new List<Entry>();

        int Emit(List<Entry> into, FolderNode node, int depth, string? parentFull, FolderId? parent)
        {
            var label = node.Folder.IsSystem ? localizer[$"folder.role.{node.Folder.Role}"] : node.Label;
            var full = parentFull is null ? label : DisplayText.Path(localizer, [parentFull, label]);
            var kids = node.Children.Where(c => !c.IsSystem).ToList();
            var index = into.Count;
            into.Add(new Entry(node.Folder, 0, new FolderPlacement(depth, kids.Count > 0, label, parent, full), 0));
            var below = 0;
            foreach (var kid in kids)
            {
                below += Emit(into, nodes[kid.Id], depth + 1, full, node.Folder.Id);
            }

            into[index] = into[index] with { SubfoldersCount = below, Position = node.Folder.IsSystem ? 0 : index };
            return below + FolderItemViewModel.CountOf(node.Folder);
        }

        foreach (var folder in folders.Where(f => f.IsSystem))
        {
            Emit(system, nodes[folder.Id], 0, null, null);
        }

        foreach (var folder in folders.Where(f => !f.IsSystem && nodes[f.Id].Parent is null))
        {
            Emit(user, nodes[folder.Id], 0, null, null);
        }

        // Subfolders of special folders keep their own colour rank among the user's folders.
        for (var i = 0; i < system.Count; i++)
        {
            if (!system[i].Folder.IsSystem)
            {
                system[i] = system[i] with { Position = user.Count + i };
            }
        }

        return (system, user);
    }

    /// <summary>Every folder in navigation order (special folders and their subfolders, then the user's tree).</summary>
    public static IReadOnlyList<Entry> InTreeOrder(IReadOnlyList<MailFolder> folders, Localizer localizer)
    {
        var (system, user) = Arrange(folders, localizer);
        return [.. system, .. user];
    }

    /// <summary>The name of each folder with its parents ("Banque › CIC"), for lists that show every folder flat.</summary>
    public static IReadOnlyDictionary<FolderId, string> FullLabels(IReadOnlyList<MailFolder> folders, Localizer localizer) =>
        InTreeOrder(folders, localizer).ToDictionary(e => e.Folder.Id, e => e.Placement.FullLabel);

    /// <summary>Rows for every folder in navigation order (none folded), for menus such as "Move to".</summary>
    public static IReadOnlyList<FolderItemViewModel> Rows(IReadOnlyList<MailFolder> folders, Localizer localizer) =>
        [.. InTreeOrder(folders, localizer).Select(e => new FolderItemViewModel(e.Folder, localizer, e.Position, e.Placement))];

    /// <summary>Folds and unfolds the rows as <paramref name="expansion"/> says (rows are in tree order).</summary>
    public static void ApplyExpansion(IEnumerable<FolderItemViewModel> rows, FolderExpansion expansion)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(expansion);
        var seen = new Dictionary<FolderId, FolderItemViewModel>();
        foreach (var row in rows)
        {
            row.IsExpanded = row.HasChildren && expansion.IsExpanded(row.Folder.Id);
            row.IsShown = row.Placement.Parent is not { } parent
                || !seen.TryGetValue(parent, out var above)
                || (above.IsShown && above.IsExpanded);
            seen[row.Folder.Id] = row;
        }
    }

    /// <summary>Updates rows in place (only rows whose folder, place or language changed are rebuilt), then folds them.</summary>
    public static void Merge(ObservableCollection<FolderItemViewModel> target, IReadOnlyList<Entry> entries, Localizer localizer, FolderExpansion expansion)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ListMerge.Apply(
            target,
            entries,
            item => item.Folder.Id,
            entry => entry.Folder.Id,
            entry => new FolderItemViewModel(entry.Folder, localizer, entry.Position, entry.Placement, expansion) { SubfoldersCount = entry.SubfoldersCount },
            (item, entry) => item.Shows(entry.Folder, entry.Position, localizer, entry.Placement));
        foreach (var (item, entry) in target.Zip(entries))
        {
            item.SubfoldersCount = entry.SubfoldersCount;
        }

        ApplyExpansion(target, expansion);
    }
}

/// <summary>
/// Which folders show their subfolders, shared by every account section of the navigation and kept on this computer.
/// Folded by default.
/// </summary>
public sealed class FolderExpansion
{
    private readonly HashSet<FolderId> _expanded = [];
    private MailQueries? _store;

    public event EventHandler? Changed;

    public bool IsExpanded(FolderId folder) => _expanded.Contains(folder);

    /// <summary>Reads what was unfolded last time, and remembers changes from now on.</summary>
    public async Task AttachAsync(MailQueries queries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queries);
        _store = queries;
        foreach (var id in await queries.GetExpandedFoldersAsync(cancellationToken))
        {
            _expanded.Add(id);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Toggle(FolderId folder) => Set(folder, !IsExpanded(folder));

    public void Set(FolderId folder, bool expanded)
    {
        if (expanded ? !_expanded.Add(folder) : !_expanded.Remove(folder))
        {
            return;
        }

        if (_store is { } store)
        {
            UiTasks.Observe(store.SetFolderExpandedAsync(folder, expanded, CancellationToken.None));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Unfolds every folder above <paramref name="folder"/> so that it can be seen.</summary>
    public void Reveal(MailFolder folder, IReadOnlyList<MailFolder> all)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(all);
        foreach (var ancestor in all.Where(a => a.Id != folder.Id && FolderTree.IsWithin(folder, a)))
        {
            Set(ancestor.Id, true);
        }
    }
}

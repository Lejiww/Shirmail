// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A folder the rules put new mail in, with how many messages, shown above the list until the user looks.</summary>
public sealed class SortedFolderItem(FolderId folder, string name, int count, string accessibleName)
{
    public FolderId Folder { get; } = folder;

    public string Name { get; } = name;

    public int Count { get; } = count;

    public string CountText { get; } = count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public string AccessibleName { get; } = accessibleName;
}

/// <summary>Where the rules put new mail: said above the list, and followed when a notification is pressed.</summary>
public sealed partial class MailboxViewModel
{
    /// <summary>How many times a folder is read again while a message a rule moved there is awaited.</summary>
    internal const int RevealAttempts = 4;

    /// <summary>Wait between two readings of that folder.</summary>
    internal static readonly TimeSpan RevealPause = TimeSpan.FromSeconds(2);

    /// <summary>Longest wait for the move to reach the server before the folder is read anyway.</summary>
    internal static readonly TimeSpan RevealSendWait = TimeSpan.FromSeconds(15);

    // New messages the rules put in each folder since the user last looked (kept by the shell for each account).
    private Dictionary<FolderId, int> _sortedByRules = [];

    /// <summary>Folders the rules put new mail in since the user last looked, the fullest first.</summary>
    public ObservableCollection<SortedFolderItem> SortedFolders { get; } = [];

    public bool HasSortedFolders => SortedFolders.Count > 0;

    /// <summary>"Your rules sorted 3 new messages:", before the folders.</summary>
    public string SortedFoldersText => _localizer.Plural("rules.sorted.banner", SortedFolders.Sum(f => f.Count));

    /// <summary>The account's count of messages the rules sorted, kept by the shell while other accounts are shown.</summary>
    internal void ShareSortedTally(Dictionary<FolderId, int> tally)
    {
        _sortedByRules = tally;
        RefreshSortedFolders();
    }

    /// <summary>
    /// Counts the new mail a rule just moved out of the inbox, by folder (not the messages sent to the Trash or to
    /// Spam, nor those silenced: they are meant to go unseen). True when something was counted.
    /// </summary>
    internal static bool Tally(Dictionary<FolderId, int> tally, IReadOnlyList<RulePlacement> placements)
    {
        ArgumentNullException.ThrowIfNull(tally);
        ArgumentNullException.ThrowIfNull(placements);
        var added = false;
        foreach (var placement in placements.Where(p => !p.Silenced))
        {
            tally[placement.Folder] = tally.GetValueOrDefault(placement.Folder) + 1;
            added = true;
        }

        return added;
    }

    /// <summary>The banner again from the count (a folder not read yet, or deleted, is not shown).</summary>
    internal void RefreshSortedFolders()
    {
        var folders = _folders.ToDictionary(f => f.Id);
        var shown = _sortedByRules.Where(p => folders.ContainsKey(p.Key))
            .Select(p => (Folder: p.Key, Count: p.Value, Name: folders[p.Key] is { IsSystem: true } system ? _localizer[$"folder.role.{system.Role}"] : folders[p.Key].Name))
            .OrderByDescending(p => p.Count).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        SortedFolders.Clear();
        foreach (var (folder, count, name) in shown)
        {
            SortedFolders.Add(new SortedFolderItem(folder, name, count, _localizer.Plural("rules.sorted.folder", count, ("folder", name))));
        }

        OnPropertyChanged(nameof(HasSortedFolders));
        OnPropertyChanged(nameof(SortedFoldersText));
    }

    /// <summary>Opens a folder of the banner: the user looked, the folder leaves the banner.</summary>
    [RelayCommand]
    private void OpenSortedFolder(SortedFolderItem? item)
    {
        if (item is null)
        {
            return;
        }

        _sortedByRules.Remove(item.Folder);
        RefreshSortedFolders();
        if (SystemFolders.Concat(UserFolders).FirstOrDefault(f => f.Folder.Id == item.Folder) is { } folder)
        {
            SelectedFolder = folder;
        }
    }

    [RelayCommand]
    private void DismissSortedFolders()
    {
        _sortedByRules.Clear();
        RefreshSortedFolders();
    }

    /// <summary>A folder of the banner opened another way: it leaves the banner too.</summary>
    private void ForgetSortedFolder(FolderId folder)
    {
        if (_sortedByRules.Remove(folder))
        {
            RefreshSortedFolders();
        }
    }

    /// <summary>
    /// Selects the message of <paramref name="messageId"/> a rule moved to <paramref name="folder"/> (the folder is
    /// already shown). The move is sent to the server first, then the folder is read until the message is in it,
    /// a few times at most; it stops as soon as the user opens another folder or another message.
    /// </summary>
    internal async Task RevealMovedMessageAsync(FolderId folder, string messageId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        MessageItemViewModel? Find() => Messages.FirstOrDefault(m => string.Equals(m.Summary.MessageIdHeader, messageId, StringComparison.Ordinal));
        bool StillWanted() => !_disposed && SelectedFolder?.Folder.Id == folder && SelectedMessage is null && !IsSearchActive;

        if (Find() is { } row)
        {
            SelectedMessage = row;
            return;
        }

        await Task.WhenAny(_actions.WhenSentAsync(Account.Id), Task.Delay(RevealSendWait, _time, cancellationToken));
        for (var attempt = 0; attempt < RevealAttempts && StillWanted(); attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(RevealPause, _time, cancellationToken);
            }

            // Read now, even if it was read a moment ago: possibly before the server moved the message.
            if (!_downloadingFolders.Contains(folder))
            {
                _readAt.Remove(folder);
                await DownloadFolderAsync(Account.Id, folder);
            }

            if (!StillWanted())
            {
                return;
            }

            if (Find() is { } found)
            {
                SelectedMessage = found;
                return;
            }
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Folders downloaded for the first time: the account's first download and a folder opened before it was ever read.</summary>
public sealed partial class MailboxViewModel
{
    // Folders read on the server on their own, as soon as they are opened (a folder, or each folder of a unified
    // view): a loading animation shows instead of "no messages", and each page appears as soon as it is saved.
    private readonly HashSet<FolderId> _downloadingFolders = [];

    // When each folder was last read on its own: opened again within a minute, it is not read again.
    private readonly Dictionary<FolderId, DateTimeOffset> _readAt = [];

    /// <summary>How long a folder read on the server on its own counts as fresh when it is opened again.</summary>
    public static readonly TimeSpan FolderFreshness = TimeSpan.FromMinutes(1);

    /// <summary>A folder shown (or one of the folders of the unified view) is being read on the server, or the list is being refreshed.</summary>
    public bool IsFolderDownloading => IsRefreshing || (IsUnified
        ? _unifiedInboxes.Keys.Any(_downloadingFolders.Contains)
        : SelectedFolder is { } folder && _downloadingFolders.Contains(folder.Folder.Id));

    /// <summary>Nothing to show yet while the folder downloads: the list shows a loading animation.</summary>
    public bool ShowsFolderLoader => IsFolderDownloading && Messages.Count == 0 && !IsFirstDownload;

    /// <summary>Messages shown, the rest still arriving: a thin bar runs above the list.</summary>
    public bool ShowsFolderProgress => IsFolderDownloading && Messages.Count > 0;

    /// <summary>The shell is synchronizing the list shown (the refresh button, F5): the list says it is loading.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolderDownloading), nameof(ShowsFolderLoader), nameof(ShowsFolderProgress), nameof(IsEmpty), nameof(IsCountPending))]
    public partial bool IsRefreshing { get; set; }

    private void NotifyFolderDownload()
    {
        OnPropertyChanged(nameof(IsFolderDownloading));
        OnPropertyChanged(nameof(ShowsFolderLoader));
        OnPropertyChanged(nameof(ShowsFolderProgress));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsCountPending));
    }

    // A search (or the flagged view, which is one) shows its own results: a folder read meanwhile leaves them alone.
    private bool IsShown(FolderId folder) => !IsSearchActive && _searchesRunning == 0 && (IsUnified ? _unifiedInboxes.ContainsKey(folder) : SelectedFolder?.Folder.Id == folder);

    /// <summary>
    /// Reads the folders of the list just opened on the server, each on its own and all at once (one per account
    /// in a unified view), unless they were read less than <see cref="FolderFreshness"/> ago.
    /// </summary>
    private void ReadShownFoldersOnServer()
    {
        if (IsUnified)
        {
            foreach (var (folder, account) in _unifiedInboxes)
            {
                UiTasks.Observe(DownloadFolderAsync(account.Id, folder));
            }
        }
        else if (SelectedFolder is { } shown)
        {
            UiTasks.Observe(DownloadFolderAsync(Account.Id, shown.Folder.Id));
        }
    }

    private async Task DownloadFolderAsync(Domain.Accounts.AccountId accountId, FolderId folder)
    {
        var now = _time.GetUtcNow();
        if (_readAt.TryGetValue(folder, out var readAt) && now - readAt < FolderFreshness)
        {
            return;
        }

        if (!_downloadingFolders.Add(folder))
        {
            return;
        }

        _readAt[folder] = now;
        NotifyFolderDownload();
        var token = _lifetime.Token;
        SyncReport report;
        try
        {
            var progress = new Progress<SyncProgress>(_ =>
            {
                if (IsShown(folder) && !token.IsCancellationRequested)
                {
                    UiTasks.Observe(RefreshSoon());
                }
            });
            report = await Task.Run(() => _sync.SyncFolderNowAsync(accountId, folder, progress, token), token);
        }
        catch (Exception) when (token.IsCancellationRequested || _disposed)
        {
            // The mailbox went while the folder was read: the next one reads it again.
            return;
        }
        finally
        {
            _downloadingFolders.Remove(folder);
            NotifyFolderDownload();
        }

        if (!report.Succeeded)
        {
            // Offline or refused: the shell's pass reports why, and retries; opened again, the folder is read again.
            _readAt.Remove(folder);
            _feedback.RequestSync();
            return;
        }

        if (report.NewMessages > 0)
        {
            // New mail goes through a whole pass: the rules sort it, then it is told.
            _feedback.RequestSync();
        }

        if (IsShown(folder) && !token.IsCancellationRequested && !_disposed)
        {
            try
            {
                await RefreshFromCacheAsync(token);
            }
            catch (Exception) when (token.IsCancellationRequested || _disposed)
            {
                // Gone meanwhile.
            }
        }
    }

    /// <summary>
    /// The account's first download runs: a small card, which blocks nothing, follows it while the
    /// folders and the first messages appear; an empty list means "not yet", never "no messages".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(IsCountPending), nameof(ShowsFolderLoader))]
    public partial bool IsFirstDownload { get; set; }

    /// <summary>The folder's counters are not known yet: no "0 unread" before the first page.</summary>
    public bool IsCountPending => (IsFirstDownload && FirstDownloadTotal == 0) || ShowsFolderLoader;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FirstDownloadText), nameof(FirstDownloadPercent), nameof(IsFirstDownloadMeasured))]
    public partial int FirstDownloadSaved { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FirstDownloadText), nameof(FirstDownloadPercent), nameof(IsFirstDownloadMeasured), nameof(IsCountPending))]
    public partial int FirstDownloadTotal { get; set; }

    /// <summary>The number of messages to download is known (the bar shows a fraction, not an animation).</summary>
    public bool IsFirstDownloadMeasured => FirstDownloadTotal > 0;

    public double FirstDownloadPercent => FirstDownloadTotal == 0 ? 0 : 100.0 * FirstDownloadSaved / FirstDownloadTotal;

    public string FirstDownloadText => FirstDownloadTotal == 0
        ? _localizer["firstSync.folders"]
        : _localizer.Format("firstSync.messages", ("saved", FirstDownloadSaved), ("total", FirstDownloadTotal));
}

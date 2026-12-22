// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The message list read from the cache: the Unread filter, pages, order, headings, and refreshes in place.</summary>
public sealed partial class MailboxViewModel
{
    /// <summary>
    /// The "Unread" filter above the list: only unread messages (or conversations) of the folder, read from
    /// the cache by the query itself. It stays on when the folder changes.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAllMessages))]
    public partial bool UnreadOnly { get; set; }

    /// <summary>The "All" filter is on (the opposite of <see cref="UnreadOnly"/>, for the chips).</summary>
    public bool ShowAllMessages => !UnreadOnly;

    /// <summary>Rows read while the "Unread" filter is on: they stay in the list until it is reloaded.</summary>
    private readonly HashSet<MessageKey> _readWhileFiltered = [];

    [RelayCommand]
    private void ShowAll() => UnreadOnly = false;

    [RelayCommand]
    private void ShowUnread() => UnreadOnly = true;

    partial void OnUnreadOnlyChanged(bool value)
    {
        if (!IsSearchActive)
        {
            SelectedMessage = null;
            UiTasks.Observe(LoadFirstPageAsync(CancellationToken.None));
        }
    }

    /// <summary>Lists show conversations (newest message of each) unless the user turned it off.</summary>
    private bool Grouped => _preferences.Current.GroupConversations;

    private bool _grouped;

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        if (Grouped != _grouped && !IsSearchActive)
        {
            UiTasks.Observe(LoadFirstPageAsync(CancellationToken.None));
        }
    }

    /// <summary>
    /// The list again down to the oldest entry shown (<paramref name="oldest"/>), at least one page, read in
    /// pages of the largest size allowed: new arrivals add to it instead of pushing loaded messages out.
    /// </summary>
    private async Task<IReadOnlyList<MessageSummary>> LoadedRangeAsync(IReadOnlyList<FolderId> folders, DateTimeOffset oldest, CancellationToken cancellationToken)
    {
        if (Order != MessageOrder.Newest)
        {
            // Not by date: as many rows as shown (at least a page), in the same order.
            var wanted = Math.Max(PageSize, Messages.Count);
            var rows = new List<MessageSummary>();
            while (rows.Count < wanted)
            {
                var next = await PageAsync(folders, rows.Count, Math.Min(MailQueries.MaxPage, wanted - rows.Count), cancellationToken);
                rows.AddRange(next);
                if (next.Count == 0)
                {
                    break;
                }
            }

            return rows;
        }

        var all = new List<MessageSummary>();
        while (true)
        {
            var page = all.Count == 0
                ? await PageAsync(folders, 0, MailQueries.MaxPage, cancellationToken)
                : await PageAfterAsync(folders, ListCursor.After(all[^1]), MailQueries.MaxPage, cancellationToken);
            all.AddRange(page);
            if (page.Count < MailQueries.MaxPage || page[^1].Date < oldest)
            {
                break;
            }
        }

        var keep = all.Count;
        while (keep > PageSize && all[keep - 1].Date < oldest)
        {
            keep--;
        }

        return keep == all.Count ? all : all[..keep];
    }

    private Task<IReadOnlyList<MessageSummary>> PageAsync(IReadOnlyList<FolderId> folders, int offset, CancellationToken cancellationToken) =>
        PageAsync(folders, offset, PageSize, cancellationToken);

    /// <summary>
    /// The page that follows the rows shown: newest first, read just after the last row (a deep page costs what the
    /// first one does); in the other orders, at the offset of the rows shown.
    /// </summary>
    private Task<IReadOnlyList<MessageSummary>> NextPageAsync(IReadOnlyList<FolderId> folders, CancellationToken cancellationToken) =>
        Order == MessageOrder.Newest && Messages.Count > 0
            ? PageAfterAsync(folders, ListCursor.After(Messages[^1].Summary), PageSize, cancellationToken)
            : PageAsync(folders, NextOffset, cancellationToken);

    /// <summary>Newest first only: the messages (or conversations) after <paramref name="after"/>.</summary>
    private Task<IReadOnlyList<MessageSummary>> PageAfterAsync(IReadOnlyList<FolderId> folders, ListCursor after, int count, CancellationToken cancellationToken) =>
        Grouped
            ? _queries.GetConversationsAfterAsync(folders, after, count, UnreadOnly, cancellationToken)
            : _queries.GetMessagesAfterAsync(folders, after, count, UnreadOnly, cancellationToken);

    private Task<IReadOnlyList<MessageSummary>> PageAsync(IReadOnlyList<FolderId> folders, int offset, int count, CancellationToken cancellationToken) =>
        Grouped && Order == MessageOrder.Newest
            ? _queries.GetConversationsAsync(folders, offset, count, UnreadOnly, cancellationToken)
            : folders.Count == 1
                ? _queries.GetMessagesAsync(folders[0], offset, count, UnreadOnly, cancellationToken, Order)
                : _queries.GetMessagesAsync(folders, offset, count, UnreadOnly, cancellationToken, Order);

    /// <summary>How the list is sorted (newest first by default; conversations only by date).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOrderNewest), nameof(IsOrderOldest), nameof(IsOrderSender), nameof(IsOrderLargest), nameof(IsOrderUnreadFirst))]
    public partial MessageOrder Order { get; set; }

    public bool IsOrderNewest => Order == MessageOrder.Newest;

    public bool IsOrderOldest => Order == MessageOrder.Oldest;

    public bool IsOrderSender => Order == MessageOrder.Sender;

    public bool IsOrderLargest => Order == MessageOrder.Largest;

    public bool IsOrderUnreadFirst => Order == MessageOrder.UnreadFirst;

    [RelayCommand]
    private void SortBy(MessageOrder order) => Order = order;

    /// <summary>The Date column of the table: newest first, then oldest first.</summary>
    [RelayCommand]
    private void SortByDate() => Order = Order == MessageOrder.Newest ? MessageOrder.Oldest : MessageOrder.Newest;

    /// <summary>
    /// Headings by period in a date order (off by default: in a very long list, rows of different heights make the
    /// position kept during a background refresh less exact). The other orders always show their headings.
    /// </summary>
    [ObservableProperty]
    public partial bool GroupByPeriod { get; set; }

    partial void OnGroupByPeriodChanged(bool value) => RefreshGroups();

    partial void OnOrderChanged(MessageOrder value)
    {
        if (!IsSearchActive && !ShowUnsent)
        {
            UiTasks.Observe(LoadFirstPageAsync(CancellationToken.None));
        }
    }

    /// <summary>
    /// The headings between rows: by period for a date order (today, yesterday, this week, this month, then month by
    /// month), by sender, by size, or unread / read.
    /// </summary>
    private void RefreshGroups()
    {
        string? previous = null;
        var now = _time.GetUtcNow().ToLocalTime();
        var byDate = Order is MessageOrder.Newest or MessageOrder.Oldest;
        foreach (var item in Messages)
        {
            var heading = byDate && !GroupByPeriod ? null : Heading(item, now);
            item.GroupHeader = heading != previous ? heading : null;
            previous = heading;
        }
    }

    /// <summary>The contacts of the device changed: the senders shown are named again, in place.</summary>
    public void RefreshSenders()
    {
        foreach (var item in Messages)
        {
            item.RefreshSender();
        }

        if (Order == MessageOrder.Sender)
        {
            RefreshGroups();
        }

        Reading.RefreshNames();
    }

    private string Heading(MessageItemViewModel item, DateTimeOffset now)
    {
        var date = item.Summary.Date.ToLocalTime();
        return Order switch
        {
            MessageOrder.Sender => item.Sender,
            MessageOrder.Largest => _localizer[item.Summary.Size switch
            {
                > 10L * 1024 * 1024 => "list.group.size.huge",
                > 1024L * 1024 => "list.group.size.large",
                _ => "list.group.size.small",
            }],
            MessageOrder.UnreadFirst => _localizer[item.IsUnread ? "list.group.unread" : "list.group.read"],
            _ => date.Date == now.Date ? _localizer["list.group.today"]
                : date.Date == now.Date.AddDays(-1) ? _localizer["list.group.yesterday"]
                : date.Date > now.Date.AddDays(-7) ? _localizer["list.group.week"]
                : date.Year == now.Year && date.Month == now.Month ? _localizer["list.group.month"]
                : _localizer["list.group.older"],
        };
    }

    /// <summary>
    /// Where the next page starts in the query. Under the "Unread" filter, rows read since the list was loaded
    /// are no longer part of the query: only the rows still unread count.
    /// </summary>
    private int NextOffset => UnreadOnly ? Messages.Count(m => m.IsUnread) : Messages.Count;

    /// <summary>A refreshed page, with the rows read under the "Unread" filter kept where they were.</summary>
    private IReadOnlyList<MessageSummary> KeepReadRows(IReadOnlyList<MessageSummary> page)
    {
        if (!UnreadOnly || _readWhileFiltered.Count == 0)
        {
            return page;
        }

        var listed = page.Select(s => s.Key).ToHashSet();
        var kept = Messages.Where(m => _readWhileFiltered.Contains(m.Key) && !listed.Contains(m.Key)).Select(m => m.Summary).ToList();
        return kept.Count == 0 ? page : [.. page.Concat(kept).OrderByDescending(s => s.Date).ThenByDescending(s => s.Key.Value)];
    }

    /// <summary>The folder shown gets its newest messages not cached yet downloaded in the background.</summary>
    private void PrefetchShownFolder()
    {
        if (!IsUnified && !IsSearchActive && SelectedFolder is { } folder && Messages.Count > 0)
        {
            _feedback.RequestPrefetch(Account.Id, folder.Folder.Id);
        }
    }

    /// <summary>Reloads folders and the current folder's first page from the cache.</summary>
    public async Task RefreshFromCacheAsync(CancellationToken cancellationToken)
    {
        if (IsSearchActive)
        {
            // Keep the results on screen; refresh them against the updated cache.
            await RunSearchAsync(cancellationToken);
            return;
        }

        var selectedPath = SelectedFolder?.Folder.Path;
        var selectedKey = SelectedMessage?.Key;
        await ReadFoldersAsync(cancellationToken);
        OnPropertyChanged(nameof(MoveTargets));
        if (IsUnified)
        {
            await LoadListAsync(keepLoaded: true, cancellationToken);
            if (selectedKey is { } unifiedKey && Messages.FirstOrDefault(m => m.Key == unifiedKey) is { } kept)
            {
                SelectedMessage = kept;
            }

            return;
        }

        var all = SystemFolders.Concat(UserFolders).ToList();
        var target = all.FirstOrDefault(f => f.Folder.Path == selectedPath) ?? all.FirstOrDefault(f => f.Folder.Role == SpecialFolder.Inbox) ?? all.FirstOrDefault();
        if (target is null)
        {
            SelectedFolder = null;
            Messages.Clear();
            return;
        }

        // Same folder: reload in place, keeping what was loaded and the scroll position.
        var sameFolder = SelectedFolder?.Folder.Id == target.Folder.Id;
        if (sameFolder)
        {
            SetSelectedFolderSilently(target);
        }
        else
        {
            SelectedFolder = target;
        }

        await LoadListAsync(keepLoaded: sameFolder, cancellationToken);
        if (selectedKey is { } key && Messages.FirstOrDefault(m => m.Key == key) is { } previous)
        {
            SelectedMessage = previous;
        }
    }

    public Task LoadFirstPageAsync(CancellationToken cancellationToken) => LoadListAsync(keepLoaded: false, cancellationToken);

    /// <summary>
    /// Reads the list again from the cache. <paramref name="keepLoaded"/> (a refresh of the same list) keeps
    /// every message already loaded and updates the rows in place, so the scroll position, the selection
    /// and the rows on screen stay; otherwise the list restarts at its first page.
    /// </summary>
    private async Task LoadListAsync(bool keepLoaded, CancellationToken cancellationToken)
    {
        // Nothing to show; or a refresh in place while a search is read (its results replace the list anyway).
        if ((SelectedFolder is null && !IsUnified) || (keepLoaded && _searchesRunning > 0))
        {
            return;
        }

        var generation = ++_listGeneration;
        keepLoaded &= Grouped == _grouped && Messages.Count > 0;

        // A refresh in place shows no loading state, and leaves alone a first load still running.
        if (!keepLoaded)
        {
            _loadingGeneration = generation;
            IsLoading = true;
        }

        try
        {
            _grouped = Grouped;
            if (!keepLoaded)
            {
                _readWhileFiltered.Clear();
            }

            var folders = IsUnified ? await UnifiedInboxesAsync(cancellationToken) : [SelectedFolder!.Folder.Id];
            var page = Visible(keepLoaded ? KeepReadRows(await LoadedRangeAsync(folders, Messages[^1].Summary.Date, cancellationToken)) : await PageAsync(folders, 0, cancellationToken));

            // A newer read of the list, or a search started meanwhile (its results are on screen): this one is dropped.
            if (generation != _listGeneration || IsSearchActive)
            {
                return;
            }

            var now = _time.GetUtcNow();
            if (keepLoaded)
            {
                UpdateMessages(() => ListMerge.Apply(
                    Messages,
                    page,
                    m => m.Key,
                    s => s.Key,
                    s => IsUnified ? UnifiedItem(s, now) : new MessageItemViewModel(s, _localizer, now, _contactNames),
                    (m, s) =>
                    {
                        m.Refresh(s, now);
                        return true;
                    }));

                // Rows refreshed in place may change their heading (read, sender) without changing the list.
                RefreshGroups();
            }
            else
            {
                UpdateMessages(() =>
                {
                    Messages.Clear();
                    foreach (var summary in page)
                    {
                        Messages.Add(IsUnified ? UnifiedItem(summary, now) : new MessageItemViewModel(summary, _localizer, now, _contactNames));
                    }
                });

                _serverHasOlder = true;
                _unifiedExhausted.Clear();
            }

            // The list just opened is read on the server at once, on its own, rather than at the next automatic
            // pass (a pass already running would ignore a request): its new messages appear page by page.
            if (!keepLoaded && !IsSearchActive)
            {
                ReadShownFoldersOnServer();
            }

            PrefetchShownFolder();
        }
        finally
        {
            // Only the latest full load ends the loading state: an older, slower one leaves it to the newer one.
            if (!keepLoaded && _loadingGeneration == generation)
            {
                IsLoading = false;
            }
        }
    }

    // Folders of the unified view with nothing older on their server (or that failed): not asked again until the view is opened again.
    private readonly HashSet<FolderId> _unifiedExhausted = [];

    // The full load (not a refresh in place) the loading state belongs to.
    private int _loadingGeneration;

    /// <summary>Appends the next page from the cache, downloading older messages when the cache is exhausted.</summary>
    [RelayCommand]
    private async Task LoadMoreAsync(CancellationToken cancellationToken)
    {
        if ((SelectedFolder is null && !IsUnified) || IsLoadingMore || IsLoading || IsSearchActive)
        {
            return;
        }

        var generation = _listGeneration;
        IsLoadingMore = true;
        try
        {
            if (IsUnified)
            {
                // From the cache, then, once it is exhausted, older mail from each account's server, all at once.
                var folders = _unifiedInboxes.Keys.ToList();
                var more = await NextPageAsync(folders, cancellationToken);
                var older = _unifiedInboxes.Where(f => !_unifiedExhausted.Contains(f.Key)).ToList();
                if (more.Count < PageSize && older.Count > 0)
                {
                    var results = await Task.WhenAll(older.Select(f => _sync.LoadOlderAsync(f.Value.Id, f.Key, PageSize, cancellationToken)));
                    foreach (var (folder, result) in older.Select(f => f.Key).Zip(results))
                    {
                        if (!result.Report.Succeeded || !result.HasMore)
                        {
                            _unifiedExhausted.Add(folder);
                        }
                    }

                    more = await NextPageAsync(folders, cancellationToken);
                }

                if (generation == _listGeneration)
                {
                    var seen = Messages.Select(m => m.Key).ToHashSet();
                    var at = _time.GetUtcNow();
                    UpdateMessages(() =>
                    {
                        foreach (var summary in more.Where(s => !seen.Contains(s.Key) && !_hidden.Contains(s.Key)))
                        {
                            Messages.Add(UnifiedItem(summary, at));
                        }
                    });
                }

                return;
            }

            var folderId = SelectedFolder!.Folder.Id;
            var page = await NextPageAsync([folderId], cancellationToken);
            if (page.Count < PageSize && _serverHasOlder)
            {
                var (report, _, hasMore) = await _sync.LoadOlderAsync(Account.Id, folderId, PageSize, cancellationToken);
                _serverHasOlder = report.Succeeded && hasMore;
                page = await NextPageAsync([folderId], cancellationToken);
            }

            if (generation != _listGeneration)
            {
                return;
            }

            var now = _time.GetUtcNow();
            var known = Messages.Select(m => m.Key).ToHashSet();
            UpdateMessages(() =>
            {
                foreach (var summary in page.Where(s => !known.Contains(s.Key) && !_hidden.Contains(s.Key)))
                {
                    Messages.Add(new MessageItemViewModel(summary, _localizer, now, _contactNames));
                }
            });

            PrefetchShownFolder();
        }
        catch (Exception) when (_disposed || _lifetime.IsCancellationRequested)
        {
            // The mailbox went (account removed, window closed) while older messages were read: nothing to show.
        }
        finally
        {
            IsLoadingMore = false;
        }
    }
}

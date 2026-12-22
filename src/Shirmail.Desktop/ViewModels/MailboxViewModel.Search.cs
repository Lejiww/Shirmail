// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Search of the list: on this computer as the words are typed, then on the server when asked, and actions on every match.</summary>
public sealed partial class MailboxViewModel
{
    /// <summary>Delay after the last keystroke before searching.</summary>
    public static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(300);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(TitleIcon))]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(TitleIcon))]
    public partial bool FilterUnread { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(TitleIcon))]
    public partial bool FilterFlagged { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(TitleIcon))]
    public partial bool FilterAttachments { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(TitleIcon))]
    public partial bool FilterCurrentFolder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(TitleIcon), nameof(UnreadText))]
    public partial bool IsSearchActive { get; set; }

    /// <summary>Only the flagged messages, nothing typed: the list is named "Flagged", not "Search results".</summary>
    public bool IsFlaggedView => IsSearchActive && FilterFlagged && !FilterUnread && !FilterAttachments && !FilterCurrentFolder
        && string.IsNullOrWhiteSpace(SearchText);

    public bool HasActiveFilters => FilterUnread || FilterFlagged || FilterAttachments || FilterCurrentFolder;

    internal SearchQuery CurrentQuery => new(
        Account.Id,
        SearchText,
        FilterUnread,
        FilterFlagged,
        FilterAttachments,
        FilterCurrentFolder ? SelectedFolder?.Folder.Id : null);

    [RelayCommand]
    private async Task ClearSearchAsync()
    {
        _searchCts?.Cancel();
        SearchText = string.Empty;
        FilterUnread = FilterFlagged = FilterAttachments = FilterCurrentFolder = false;
        if (IsSearchActive)
        {
            IsSearchActive = false;
            await LoadFirstPageAsync(CancellationToken.None);
        }
    }

    /// <summary>A search on the server is running (the list keeps showing what is already here).</summary>
    [ObservableProperty]
    public partial bool IsSearchingServer { get; set; }

    /// <summary>What the bar under a search says: an invitation to look on the server, then what was found there.</summary>
    [ObservableProperty]
    public partial string ServerSearchText { get; set; } = string.Empty;

    // The query last searched on the server: its result stays in the bar until the query changes.
    private SearchQuery? _serverSearched;

    // The work on the server for the search (a search, or an action on every match): the bar's Cancel stops it,
    // and so does leaving the account.
    private CancellationTokenSource? _serverWork;

    private CancellationToken StartServerWork()
    {
        _serverWork?.Cancel();
        _serverWork?.Dispose();
        _serverWork = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        return _serverWork.Token;
    }

    /// <summary>The Cancel button of the search bar: stops the search or the action on every match running on the server.</summary>
    [RelayCommand]
    private void SearchServerCancel() => _serverWork?.Cancel();

    /// <summary>What the bar under the search says, unless the search changed meanwhile (the text belongs to its query).</summary>
    private void SayForQuery(SearchQuery query, string text)
    {
        if (!_disposed && CurrentQuery == query)
        {
            ServerSearchText = text;
        }
    }

    /// <summary>
    /// Looks for the same words on the server, in the folder searched or in every folder of the account(s): the
    /// messages not downloaded yet are fetched, kept on this computer, and join the results.
    /// </summary>
    [RelayCommand]
    private async Task SearchServerAsync()
    {
        var query = CurrentQuery;
        if (query.IsEmpty)
        {
            return;
        }

        var cancellationToken = StartServerWork();
        IsSearchingServer = true;
        _serverSearched = query;
        ServerSearchText = _localizer["search.server.running"];
        var (found, added, failed) = (0, 0, false);
        try
        {
            var accounts = IsUnified ? [.. _unifiedAccounts] : new[] { Account };
            var folder = FilterCurrentFolder && !IsUnified ? SelectedFolder?.Folder.Id : null;
            foreach (var account in accounts)
            {
                var (report, foundHere, addedHere) = await Task.Run(() => _sync.SearchServerAsync(account.Id, query with { AccountId = account.Id }, folder, cancellationToken), cancellationToken);
                failed |= report.Status != SyncStatus.Success;
                found += foundHere;
                added += addedHere;
            }
        }
        catch (OperationCanceledException)
        {
            SayForQuery(query, _localizer["search.server.cancelled"]);
            return;
        }
        finally
        {
            IsSearchingServer = false;
        }

        if (added > 0 && CurrentQuery == query)
        {
            await RunSearchAsync(CancellationToken.None);
        }

        SayForQuery(
            query,
            failed && found == 0 ? _localizer["search.server.failed"]
            : added > 0 ? _localizer.Plural("search.server.added", added)
            : found > 0 ? _localizer["search.server.nothingNew"]
            : _localizer["search.server.none"]);
    }

    /// <summary>Every match of the search can be acted on at once, on the server (not only the ones shown).</summary>
    public bool CanActOnAllMatches => _cleanup is not null;

    [RelayCommand]
    private Task ArchiveAllMatchesAsync() => ActOnAllMatchesAsync(CleanupAction.Archive);

    [RelayCommand]
    private Task ReadAllMatchesAsync() => ActOnAllMatchesAsync(CleanupAction.MarkRead);

    [RelayCommand]
    private Task TrashAllMatchesAsync() => ActOnAllMatchesAsync(CleanupAction.Trash);

    /// <summary>
    /// Counts every message matching the search on the server (the folder searched, or the received mail of the
    /// account(s)), asks with that number, then applies the action there; starred messages are spared.
    /// </summary>
    private async Task ActOnAllMatchesAsync(CleanupAction action)
    {
        var query = CurrentQuery;
        if (_cleanup is null || query.IsEmpty || IsSearchingServer)
        {
            return;
        }

        var criteria = new MailSearch { Terms = query.Terms, UnreadOnly = query.UnreadOnly, FlaggedOnly = query.FlaggedOnly };
        var accounts = IsUnified ? [.. _unifiedAccounts] : new[] { Account };
        var targets = new List<CleanupTarget>();
        var cancellationToken = StartServerWork();
        IsSearchingServer = true;
        _serverSearched = query;
        ServerSearchText = _localizer["cleanup.counting"];
        var total = 0;
        try
        {
            foreach (var account in accounts)
            {
                IReadOnlyList<FolderId> folders = FilterCurrentFolder && !IsUnified && SelectedFolder is { } shown
                    ? [shown.Folder.Id]
                    : [.. (await _cleanup.DefaultFoldersAsync(account.Id, cancellationToken)).Select(f => f.Id)];
                var target = new CleanupTarget(account.Id, folders, criteria);
                var (status, count) = await Task.Run(() => _cleanup.CountAsync(target, cancellationToken), cancellationToken);
                if (status != SyncStatus.Success)
                {
                    SayForQuery(query, _localizer["search.server.failed"]);
                    return;
                }

                total += count;
                targets.Add(target);
            }
        }
        catch (OperationCanceledException)
        {
            SayForQuery(query, _localizer["search.server.cancelled"]);
            return;
        }
        finally
        {
            IsSearchingServer = false;
        }

        if (total == 0)
        {
            SayForQuery(query, _localizer["cleanup.nothing"]);
            return;
        }

        if (!await _feedback.ConfirmAsync(
                _localizer[$"cleanup.confirm.title.{action}"],
                _localizer.Format($"cleanup.confirm.{action}", ("count", _localizer.Plural("cleanup.messages", total)), ("what", _localizer.Format("cleanup.what.search", ("search", query.Text)))),
                _localizer[$"cleanup.confirm.button.{action}"],
                destructive: action == CleanupAction.Trash)
            || _disposed)
        {
            return;
        }

        cancellationToken = StartServerWork();
        IsSearchingServer = true;
        var done = 0;
        var missing = false;
        var cancelled = false;
        try
        {
            foreach (var target in targets)
            {
                var before = done;
                var progress = new Progress<int>(n => SayForQuery(query, _localizer.Format("cleanup.applying", ("done", (before + n).ToString("N0", _localizer.Culture)), ("total", total.ToString("N0", _localizer.Culture)))));
                var result = await Task.Run(() => _cleanup.ApplyAsync(target, action, progress, cancellationToken), cancellationToken);
                missing |= result.MissingFolder;
                done += result.Done;
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped part-way: what was done stays done, and the list shows it.
            cancelled = true;
        }
        finally
        {
            IsSearchingServer = false;
        }

        if (_disposed)
        {
            return;
        }

        if (CurrentQuery == query)
        {
            await RunSearchAsync(CancellationToken.None);
        }

        await RefreshFolderCountersAsync();
        SayForQuery(
            query,
            cancelled ? _localizer["search.server.cancelled"]
            : missing && done == 0 ? _localizer[$"cleanup.missing.{action}"]
            : _localizer.Plural($"cleanup.done.{action}", done));
    }

    /// <summary>Runs the search at once, without waiting for SearchDelay.</summary>
    public async Task RunSearchAsync(CancellationToken cancellationToken)
    {
        var query = CurrentQuery;
        if (query.IsEmpty)
        {
            if (IsSearchActive)
            {
                IsSearchActive = false;
                await LoadFirstPageAsync(cancellationToken);
            }

            return;
        }

        var generation = ++_listGeneration;
        _searchesRunning++;
        try
        {
            await SearchAndShowAsync(query, generation, cancellationToken);
        }
        finally
        {
            _searchesRunning--;
        }
    }

    // Searches being read: the folders read on the server meanwhile do not refresh the list under them.
    private int _searchesRunning;

    private async Task SearchAndShowAsync(SearchQuery query, int generation, CancellationToken cancellationToken)
    {
        IReadOnlyList<MessageSummary> results;
        Dictionary<FolderId, Account>? owners = null;
        if (IsUnified && !FilterCurrentFolder)
        {
            // Every account, merged by date like the unified list itself.
            var merged = new List<(MessageSummary Summary, Account Owner)>();
            foreach (var account in _unifiedAccounts)
            {
                foreach (var summary in await _search.ExecuteAsync(query with { AccountId = account.Id }, cancellationToken))
                {
                    merged.Add((summary, account));
                }
            }

            var top = merged.OrderByDescending(m => m.Summary.Date).ThenByDescending(m => m.Summary.Key.Value).Take(SearchQuery.MaxResults).ToList();
            results = [.. top.Select(m => m.Summary)];
            owners = top.GroupBy(m => m.Summary.FolderId).ToDictionary(g => g.Key, g => g.First().Owner);
        }
        else
        {
            results = await _search.ExecuteAsync(query, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (generation != _listGeneration)
        {
            return;
        }

        var now = _time.GetUtcNow();
        ShowUnsent = false;
        // The message open stays open when the results still hold it: the search that follows the typing, a filter
        // or a refresh lists them again, sometimes just after the user picked one.
        var selectedKey = SelectedMessage?.Key;
        SelectedMessage = null;
        UpdateMessages(() =>
        {
            Messages.Clear();
            foreach (var summary in results.Where(s => !_hidden.Contains(s.Key)))
            {
                Messages.Add(new MessageItemViewModel(summary, _localizer, now, _contactNames) { Owner = owners?.GetValueOrDefault(summary.FolderId) });
            }
        });
        if (selectedKey is { } key && Messages.FirstOrDefault(m => m.Key == key) is { } kept)
        {
            SelectedMessage = kept;
        }

        IsSearchActive = true;
        if (query != _serverSearched)
        {
            // A new search: the bar invites to look on the server (the result of the last one belongs to its query).
            ServerSearchText = _localizer["search.server.invite"];
        }
        OnPropertyChanged(nameof(UnreadText));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void ScheduleSearch()
    {
        if (_disposed)
        {
            return;
        }

        OnPropertyChanged(nameof(HasActiveFilters));
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _searchCts.Token;
        UiTasks.Observe(DelayedSearchAsync(token));
    }

    private async Task DelayedSearchAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(SearchDelay, _time, cancellationToken);
        await RunSearchAsync(cancellationToken);
    }

    partial void OnSearchTextChanged(string value) => ScheduleSearch();

    partial void OnFilterUnreadChanged(bool value) => ScheduleSearch();

    partial void OnFilterFlaggedChanged(bool value) => ScheduleSearch();

    partial void OnFilterAttachmentsChanged(bool value) => ScheduleSearch();

    partial void OnFilterCurrentFolderChanged(bool value) => ScheduleSearch();
}

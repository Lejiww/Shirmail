// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Compose;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// Folders, message list and reading pane of one account. Reads the local cache first and lets the
/// shell trigger server synchronization; never talks to the network or the database directly.
/// </summary>
public sealed partial class MailboxViewModel : ObservableObject, IDisposable
{
    public const int PageSize = 100;

    private readonly MailQueries _queries;
    private readonly SynchronizeAccount _sync;
    private readonly MessageActions _actions;
    private readonly SenderLists? _senders;
    private readonly MailboxCleanup? _cleanup;
    private readonly Composer _composer;
    private readonly SearchMessages _search;
    private readonly IShellFeedback _feedback;
    private readonly AttachmentDownloads _downloads;
    private readonly IFileDialogs _files;
    private readonly MessageImages _images;
    private readonly MessageHeaders? _headers;
    private readonly MailRules? _rules;
    private readonly Shirmail.Application.Preferences.IPreferencesStore? _preferencesStore;
    private readonly PreferencesSession _preferences;
    private readonly HtmlEditorSupport _webView;
    private readonly Application.Calendar.MeetingInvitations? _meetings;
    private readonly TimeZoneInfo _calendarZone;
    private CancellationTokenSource? _searchCts;
    private readonly Localizer _localizer;
    private readonly ContactNames? _contactNames;
    private readonly TimeProvider _time;
    private readonly FolderExpansion _expansion;
    private readonly ManageFolders? _manageFolders;
    private CancellationTokenSource? _readingCts;
    private bool _serverHasOlder = true;

    // Each request that replaces the message list takes a new number; a slower, older one (a cache
    // refresh after synchronization finishing after a search, for example) does not touch the list.
    private int _listGeneration;

    // Ends with the view model: the work it started in the background stops.
    private readonly CancellationTokenSource _lifetime = new();

    // Unified inbox: the folders of the selected message's account (move targets).
    private IReadOnlyList<FolderItemViewModel> _ownerFolders = [];

    private readonly Application.Smime.ISmimeReader? _smime;
    private readonly Application.Smime.ISmimeKeyStore? _smimeKeys;

    public MailboxViewModel(Account account, ShellServices services, IShellFeedback feedback)
    {
        ArgumentNullException.ThrowIfNull(services);
        Account = account;
        _queries = services.Mail;
        _sync = services.Sync;
        _actions = services.Actions;
        _senders = services.Senders;
        _cleanup = services.Cleanup;
        _composer = services.Composer;
        _search = services.Search;
        _feedback = feedback;
        _webView = services.HtmlEditor;
        _meetings = services.Calendar?.Meetings;
        _calendarZone = services.CalendarZone ?? services.Time.LocalTimeZone;
        _localizer = services.Localizer;
        _contactNames = services.ContactNames;
        _time = services.Time;
        _downloads = services.Downloads;
        _files = services.Files;
        _images = services.Images;
        _headers = services.Headers;
        _rules = services.Rules;
        _smime = services.SmimeReader;
        _smimeKeys = services.SmimeKeys;
        _preferencesStore = services.PreferencesStore;
        _preferences = services.Preferences;
        _undoWindow = services.UndoWindow;
        _expansion = services.Expansion;
        _manageFolders = services.Folders;
        _preferences.Changed += OnPreferencesChanged;
        _expansion.Changed += OnExpansionChanged;

        // Updated in place, without IsLoading: the empty notice follows the row count.
        Messages.CollectionChanged += (_, _) =>
        {
            if (_wasEmpty != (Messages.Count == 0))
            {
                _wasEmpty = Messages.Count == 0;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(ShowsFolderLoader));
                OnPropertyChanged(nameof(ShowsFolderProgress));
                OnPropertyChanged(nameof(IsCountPending));
            }
        };
        Reading = CreateReading();
        Reading.ActionRequested += OnReadingActionRequested;
        Unsent = new UnsentViewModel(account, services.Composer, services.Outbox, feedback, services.Localizer, services.Time) { Send = services.Send };
        Messages.CollectionChanged += (_, _) =>
        {
            // Headings are computed once per batch of changes, not once per row.
            if (_groupUpdates > 0)
            {
                _groupsStale = true;
                return;
            }

            RefreshGroups();
        };
        _refresh = new CoalescedRefresh(RefreshFromCacheAsync);
    }

    public UnsentViewModel Unsent { get; }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Leaving the account (or closing): what is waiting to be undone is applied now, on the server and in the
        // cache only; this view model is no longer shown and is left alone.
        if (TakePendingRemoval() is { } pending)
        {
            UiTasks.Observe(RunActionAsync(pending.Rows.Select(r => r.Item).ToList(), pending.Action));
        }

        _preferences.Changed -= OnPreferencesChanged;
        _expansion.Changed -= OnExpansionChanged;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _serverWork?.Cancel();
        _serverWork?.Dispose();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _readingCts?.Cancel();
        _readingCts?.Dispose();
        Reading.ActionRequested -= OnReadingActionRequested;
        Reading.Dispose();
    }

    // Changes of the list made in one go (a page loaded, rows merged): the headings follow once, at the end.
    private int _groupUpdates;
    private bool _groupsStale;

    private void UpdateMessages(Action change)
    {
        _groupUpdates++;
        try
        {
            change();
        }
        finally
        {
            if (--_groupUpdates == 0 && _groupsStale)
            {
                _groupsStale = false;
                RefreshGroups();
            }

            // Ticked rows that left the list (read again, moved elsewhere) are no longer ticked.
            if (_groupUpdates == 0 && IsPicking && _selection.Any(item => !Messages.Contains(item)))
            {
                SetSelection([.. Messages.Where(m => m.IsPicked)]);
            }
        }
    }

    // Refreshes asked while one runs (a download reporting each page) are merged into one more refresh.
    private readonly CoalescedRefresh _refresh;

    /// <summary>Refreshes the list from the cache soon: at most one refresh runs, and one more follows if asked meanwhile.</summary>
    internal Task RefreshSoon() => _disposed ? Task.CompletedTask : _refresh.Request(_lifetime.Token);

    /// <summary>Reply, reply all or forward from the card of a message of the conversation.</summary>
    private void OnReadingActionRequested(object? sender, ThreadActionEventArgs e)
    {
        switch (e.Action)
        {
            case ThreadAction.Reply:
                UiTasks.Observe(StartReplyAsync(e.Item, e.Reading, replyAll: false));
                break;
            case ThreadAction.ReplyAll:
                UiTasks.Observe(StartReplyAsync(e.Item, e.Reading, replyAll: true));
                break;
            case ThreadAction.Forward:
                UiTasks.Observe(ForwardAsync(e.Item, e.Reading));
                break;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMessages))]
    public partial bool ShowUnsent { get; set; }

    public bool ShowMessages => !ShowUnsent;

    [RelayCommand]
    private async Task OpenUnsentAsync()
    {
        await Unsent.RefreshAsync(CancellationToken.None);
        SelectedMessage = null;
        ShowUnsent = true;
    }

    [RelayCommand]
    private Task ReplyAsync() => WithReadingAsync(reading => StartReplyAsync(reading.Item, reading.Pane, replyAll: false));

    [RelayCommand]
    private Task ReplyAllAsync() => WithReadingAsync(reading => StartReplyAsync(reading.Item, reading.Pane, replyAll: true));

    [RelayCommand]
    private Task ForwardAsync() => WithReadingAsync(reading => ForwardAsync(reading.Item, reading.Pane));

    /// <summary>
    /// Runs an answer on the message it is about: the one shown, or the row of a long press, read in a pane of its
    /// own for its content without being opened.
    /// </summary>
    private async Task WithReadingAsync(Func<(MessageItemViewModel Item, ReadingViewModel Pane), Task> answer)
    {
        if (_menuTarget is { } row && !ReferenceEquals(row, SelectedMessage))
        {
            _menuTarget = null;
            using var pane = CreateReading();
            await pane.ShowAsync(row, _lifetime.Token);
            await answer((row, pane));
        }
        else if (SelectedMessage is { } item)
        {
            await answer((item, Reading));
        }
    }

    /// <summary>Opens a reply to <paramref name="item"/>, quoting the content loaded in <paramref name="reading"/>.</summary>
    /// <summary>Opens a reply to <paramref name="item"/>; it keeps the whole References chain of the conversation, read from the cache.</summary>
    internal async Task StartReplyAsync(MessageItemViewModel item, ReadingViewModel reading, bool replyAll)
    {
        var draft = await _composer.CreateReplyAsync(AccountOf(item), item.Summary, reading.Content, replyAll, QuoteTexts(item), _lifetime.Token);

        // An answer to an encrypted message starts encrypted; leaving without encryption is then asked explicitly.
        _feedback.OpenCompose(draft with { QuotesEncrypted = reading.IsDecrypted }, ComposeKind.Reply);
    }

    internal async Task ForwardAsync(MessageItemViewModel item, ReadingViewModel reading)
    {
        var forward = await _composer.PrepareForwardAsync(AccountOf(item), item.Summary, reading.Content, QuoteTexts(item), _lifetime.Token);
        _feedback.OpenCompose(forward.Draft with { QuotesEncrypted = reading.IsDecrypted }, ComposeKind.Forward);
        if (forward.AttachmentsTooLarge)
        {
            _feedback.Notify(_localizer["compose.forward.tooLarge"]);
        }
        else if (forward.Missing.Count > 0)
        {
            _feedback.Notify(_localizer.Plural("compose.forward.missing", forward.Missing.Count));
        }
    }

    /// <summary>A reading pane of its own, for a message opened in a separate window.</summary>
    internal ReadingViewModel CreateReading() => new(Account, _queries, _downloads, _images, _preferences, _files, _feedback, _localizer) { ContactNames = _contactNames, Headers = _headers, PreferencesStore = _preferencesStore, WebView = _webView, Meetings = _meetings, CalendarZone = _calendarZone, Rules = _rules, Smime = _smime, SmimeKeys = _smimeKeys, FolderRoleOf = RoleOf };

    /// <summary>The kind of folder a message is in, when this mailbox knows it.</summary>
    private SpecialFolder? RoleOf(MessageSummary summary) =>
        (IsUnified ? _ownerFolders : SystemFolders.Concat(UserFolders)).FirstOrDefault(f => f.Folder.Id == summary.FolderId)?.Folder.Role
        ?? (IsUnified ? UnifiedRole : SelectedFolder?.Folder.Role);

    private QuoteTexts QuoteTexts(MessageItemViewModel item) => MeetingTexts.Quote(item.Summary, item.Subject, _localizer);

    /// <summary>
    /// Folders a message can be moved to: every selectable folder of its account except the one it is in
    /// (in the unified inbox, the folders of the selected message's account).
    /// </summary>
    public IReadOnlyList<FolderItemViewModel> MoveTargets => IsUnified
        ? [.. _ownerFolders.Where(f => f.Folder.IsSelectable && f.Folder.Id != SelectedMessage?.Summary.FolderId)]
        : [.. SystemFolders.Concat(UserFolders).Where(f => f.Folder.IsSelectable && f.Folder.Id != SelectedFolder?.Folder.Id)];

    /// <summary>
    /// The folder the message shown is in (in the unified inbox, once its account's folders are read), so that a
    /// message found by a search or among every inbox still says where it is.
    /// </summary>
    public FolderItemViewModel? ShownFolder => SelectedMessage is { } shown
        ? (IsUnified ? _ownerFolders : SystemFolders.Concat(UserFolders)).FirstOrDefault(f => f.Folder.Id == shown.Summary.FolderId)
        : null;

    /// <summary>"In Inbox": the folder of the message shown, for screen readers and the tooltip.</summary>
    public string ShownFolderText => ShownFolder is { } folder ? _localizer.Format("reading.folder", ("folder", folder.FullName)) : string.Empty;

    /// <summary>The account a message belongs to.</summary>
    internal Account AccountOf(MessageItemViewModel item) => item.Owner ?? Account;

    public Account Account { get; }

    public ObservableCollection<FolderItemViewModel> SystemFolders { get; } = [];

    public ObservableCollection<FolderItemViewModel> UserFolders { get; } = [];

    public ObservableCollection<MessageItemViewModel> Messages { get; } = [];

    public ReadingViewModel Reading { get; }

    public bool HasUserFolders => UserFolders.Count > 0;

    private bool _wasEmpty = true;

    public bool IsEmpty => !IsLoading && !IsFirstDownload && !IsFolderDownloading && Messages.Count == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(TitleIcon), nameof(UnreadText), nameof(IsFolderDownloading), nameof(ShowsFolderLoader), nameof(ShowsFolderProgress), nameof(IsEmpty), nameof(IsJunkShown), nameof(Subtitle))]
    public partial FolderItemViewModel? SelectedFolder { get; set; }

    /// <summary>The Spam folder is shown: its messages offer "Not spam" instead of "Report spam".</summary>
    public bool IsJunkShown => IsUnified ? UnifiedRole == SpecialFolder.Junk : SelectedFolder?.Folder.Role == SpecialFolder.Junk;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial MessageItemViewModel? SelectedMessage { get; set; }

    public bool HasSelection => SelectedMessage is not null;

    /// <summary>Back to the list (narrow layout).</summary>
    [RelayCommand]
    private void CloseReading() => SelectedMessage = null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingMore { get; set; }

    /// <summary>Icon of what the list shows (folder, all inboxes, search), on the coloured chip next to the title.</summary>
    public Icons.IconKind TitleIcon => IsFlaggedView ? Icons.IconKind.Star : IsSearchActive ? Icons.IconKind.Search : IsUnified ? UnifiedIcon(UnifiedRole) : SelectedFolder?.Icon ?? Icons.IconKind.Inbox;

    public string Title => IsFlaggedView ? _localizer["nav.flaggedEverywhere"] : IsSearchActive ? _localizer["search.title"] : IsUnified ? _localizer[UnifiedTitleKey(UnifiedRole)] : SelectedFolder?.Name ?? string.Empty;

    /// <summary>
    /// Under the title, in small: the mailbox the list belongs to (the name given to the account, else its address;
    /// those of every account in a unified view), so that the inbox of one account is never taken for another's.
    /// </summary>
    public string Subtitle => IsUnified
        ? DisplayText.List(_localizer, _unifiedAccounts.Select(a => a.NameOrAddress))
        : Account.NameOrAddress;

    /// <summary>The name of a unified view, in the navigation and above its list.</summary>
    public static string UnifiedTitleKey(SpecialFolder role) => role == SpecialFolder.Inbox ? "nav.allInboxes" : $"nav.unified.{role}";

    public static Icons.IconKind UnifiedIcon(SpecialFolder role) => role switch
    {
        SpecialFolder.Sent => Icons.IconKind.Sent,
        SpecialFolder.Drafts => Icons.IconKind.Draft,
        SpecialFolder.Junk => Icons.IconKind.Spam,
        _ => Icons.IconKind.AllInboxes,
    };

    public string UnreadText => IsSearchActive
        ? _localizer.Plural(Messages.Count >= SearchQuery.MaxResults ? "search.results.capped" : "search.results", Messages.Count)
        : IsUnified ? _localizer.Plural("list.unread", _unifiedUnread)
        : SelectedFolder is { } folder ? _localizer.Plural("list.unread", folder.Folder.UnreadCount) : string.Empty;

    public string PositionText => SelectedMessage is { } message
        ? _localizer.Format("reading.position", ("index", Messages.IndexOf(message) + 1), ("total", IsUnified ? Messages.Count : SelectedFolder?.Folder.TotalCount ?? Messages.Count))
        : string.Empty;

    /// <summary>Reads the folders again (created, renamed, moved or deleted on the server).</summary>
    internal Task ReloadFoldersAsync() => RefreshFolderCountersAsync();

    private async Task RefreshFolderCountersAsync()
    {
        await ReadFoldersAsync(CancellationToken.None);
        if (IsUnified)
        {
            await UnifiedInboxesAsync(CancellationToken.None);
        }

        OnPropertyChanged(nameof(UnreadText));
        OnPropertyChanged(nameof(MoveTargets));
    }

    private readonly ReadOrder _folderReads = new();

    /// <summary>Reads the folders and shows them, unless a read started later is already on screen.</summary>
    private async Task ReadFoldersAsync(CancellationToken cancellationToken)
    {
        var read = _folderReads.Start();
        var folders = await _queries.GetFoldersAsync(Account.Id, cancellationToken);
        if (_folderReads.Shows(read))
        {
            ShowFolders(folders);
        }
    }

    /// <summary>Updates the folder rows in place: only folders whose name or counters changed are rebuilt.</summary>
    private void ShowFolders(IReadOnlyList<MailFolder> folders)
    {
        var selectedId = SelectedFolder?.Folder.Id;
        _suppressFolderReload = true;
        try
        {
            _folders = folders;
            var (system, user) = FolderLayout.Arrange(folders, _localizer);
            FolderLayout.Merge(SystemFolders, system, _localizer, _expansion);
            FolderLayout.Merge(UserFolders, user, _localizer, _expansion);
            if (selectedId is { } id && !ReferenceEquals(SelectedFolder, SystemFolders.Concat(UserFolders).FirstOrDefault(f => f.Folder.Id == id)))
            {
                SelectedFolder = SystemFolders.Concat(UserFolders).FirstOrDefault(f => f.Folder.Id == id) ?? SelectedFolder;
            }
        }
        finally
        {
            _suppressFolderReload = false;
        }

        // The counters were updated in place: the header's count follows the badges.
        RefreshSortedFolders();
        OnPropertyChanged(nameof(HasUserFolders));
        OnPropertyChanged(nameof(UnreadText));
        OnPropertyChanged(nameof(PositionText));
    }

    private IReadOnlyList<MailFolder> _folders = [];

    /// <summary>Every folder of the account, as last read (for the folder tree and the folder menu).</summary>
    public IReadOnlyList<MailFolder> Folders => _folders;

    private void OnExpansionChanged(object? sender, EventArgs e)
    {
        FolderLayout.ApplyExpansion(SystemFolders, _expansion);
        FolderLayout.ApplyExpansion(UserFolders, _expansion);
    }

    [RelayCommand]
    private void SelectNext() => Move(+1);

    [RelayCommand]
    private void SelectPrevious() => Move(-1);

    private void Move(int delta)
    {
        if (Messages.Count == 0)
        {
            return;
        }

        var index = SelectedMessage is null ? -1 : Messages.IndexOf(SelectedMessage);
        var next = Math.Clamp(index + delta, 0, Messages.Count - 1);
        SelectedMessage = Messages[next];
    }

    partial void OnSelectedFolderChanged(FolderItemViewModel? value)
    {
        if (_suppressFolderReload)
        {
            return;
        }

        UiTasks.Observe(CommitPendingRemovalAsync());
        ShowUnsent = false;
        SelectedMessage = null;
        if (value is not null)
        {
            ForgetSortedFolder(value.Folder.Id);
        }

        IsUnified = false;
        if (IsSearchActive && !FilterCurrentFolder)
        {
            SearchText = string.Empty;
            FilterUnread = FilterFlagged = FilterAttachments = false;
            IsSearchActive = false;
        }

        _folderLoad = LoadFirstPageAsync(CancellationToken.None);
        UiTasks.Observe(_folderLoad);
    }

    // The first page of the folder chosen last, while it is read.
    private Task? _folderLoad;

    /// <summary>Completes once the list of the folder chosen last is read (at once when nothing is being read).</summary>
    public async Task WhenListLoadedAsync()
    {
        try
        {
            await (_folderLoad ?? Task.CompletedTask);
        }
        catch (OperationCanceledException)
        {
            // Another folder was chosen meanwhile: its own load follows.
        }
    }

    partial void OnSelectedMessageChanged(MessageItemViewModel? value)
    {
        _menuTarget = null;
        OnPropertyChanged(nameof(ShownFolder));
        OnPropertyChanged(nameof(ShownFolderText));
        OnPropertyChanged(nameof(PositionText));
        if (value is null && Reading.Message is not null)
        {
            // A refresh of the list can drop the selection for an instant before selecting the same
            // message again: the pane is emptied only if nothing is selected once it is done.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (SelectedMessage is null)
                {
                    ShowInReading(null);
                }
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
        else
        {
            ShowInReading(value);
        }

        if (value is { IsUnread: true })
        {
            UiTasks.Observe(SetReadAsync(value, true));
        }

        if (IsUnified && value is not null)
        {
            UiTasks.Observe(LoadOwnerFoldersAsync(value));
        }
    }

    private void ShowInReading(MessageItemViewModel? value)
    {
        if (_disposed)
        {
            return;
        }

        _readingCts?.Cancel();
        _readingCts?.Dispose();
        _readingCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        UiTasks.Observe(Reading.ShowAsync(value, _readingCts.Token));
    }

    private async Task LoadOwnerFoldersAsync(MessageItemViewModel item)
    {
        var folders = await _queries.GetFoldersAsync(AccountOf(item).Id, CancellationToken.None);
        if (ReferenceEquals(SelectedMessage, item))
        {
            _ownerFolders = FolderLayout.Rows(folders, _localizer);
            OnPropertyChanged(nameof(MoveTargets));
            OnPropertyChanged(nameof(ShownFolder));
            OnPropertyChanged(nameof(ShownFolderText));
        }
    }

    private bool _suppressFolderReload;

    private void SetSelectedFolderSilently(FolderItemViewModel? folder)
    {
        _suppressFolderReload = true;
        try
        {
            SelectedFolder = folder;
        }
        finally
        {
            _suppressFolderReload = false;
        }
    }
}

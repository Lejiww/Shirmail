// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Use cases and services the shell needs, grouped to keep constructors readable.</summary>
public sealed record ShellServices(
    AccountQueries Accounts,
    MailQueries Mail,
    SynchronizeAccount Sync,
    WatchInbox Watch,
    MessageActions Actions,
    SearchMessages Search,
    ManageAccounts ManageAccounts,
    OAuthSignIn OAuth,
    AttachmentDownloads Downloads,
    MessageImages Images,
    Composer Composer,
    SendMessage Send,
    OutboxActions Outbox,
    OutboxProcessor OutboxProcessor,
    IFileDialogs Files,
    IDesktopNotifier Notifier,
    INetworkMonitor Network,
    PreferencesSession Preferences,
    Localizer Localizer,
    TimeProvider Time,
    Func<AddAccountViewModel> CreateAddAccount,
    Func<SettingsViewModel> CreateSettings)
{
    /// <summary>Formatted message editor on this computer (unavailable: plain-text editing).</summary>
    public HtmlEditorSupport HtmlEditor { get; init; } = HtmlEditorSupport.Unavailable;

    /// <summary>Suggestions for recipient fields, from the local cache (none when not provided).</summary>
    public RecipientSuggestions? Recipients { get; init; }

    /// <summary>Contact cards on this computer, created from a recipient of a message.</summary>
    public Application.Contacts.ContactBook? Contacts { get; init; }

    /// <summary>The names saved in the contacts of the device, shown in place of those of the messages (none on a computer).</summary>
    public Application.Contacts.ContactNames? ContactNames { get; init; }

    /// <summary>The permissions of the phone (none on a computer).</summary>
    public IDevicePermissions? Permissions { get; init; }

    /// <summary>Ready-made replies (none when not provided: the editor then offers no templates).</summary>
    public MessageTemplates? Templates { get; init; }

    /// <summary>Blocked and allowed senders (none when not provided: no learning, no sorting).</summary>
    public SenderLists? Senders { get; init; }

    /// <summary>
    /// Synchronization followed by the sorting of the new mail (when not provided: made from
    /// <see cref="Sync"/>, <see cref="Senders"/> and <see cref="Rules"/>).
    /// </summary>
    public SynchronizeAndSort? SyncAndSort { get; init; }

    /// <summary>New versions of Shirmail (none when not provided: nothing is looked for).</summary>
    public UpdateViewModel? Updates { get; init; }

    /// <summary>The big clean-up on the server (none when not provided: no Clean-up page).</summary>
    public MailboxCleanup? Cleanup { get; init; }

    public Unsubscriber? Unsubscriber { get; init; }

    /// <summary>The background queue of unsubscribes (none when not provided: nothing is queued).</summary>
    public UnsubscribeWorker? UnsubscribeWorker { get; init; }

    /// <summary>Rules and automatic clean-up (none when not provided).</summary>
    public MailRules? Rules { get; init; }

    /// <summary>Keeps the device awake while something started must be finished (a phone).</summary>
    public IDeviceAwake Awake { get; init; } = AlwaysAwake.Instance;

    /// <summary>How much of the network the mail may use (everything when not provided).</summary>
    public MailPace Pace { get; init; } = new();

    /// <summary>The connections to the servers, shared by the steps of a check (none when not provided: each step finds its own).</summary>
    public MailAccess? Access { get; init; }

    /// <summary>Snooze (none when not provided).</summary>
    public SnoozeMessages? Snooze { get; init; }

    /// <summary>Full headers and origin of a message (none when not provided: no "Message details").</summary>
    public MessageHeaders? Headers { get; init; }

    /// <summary>S/MIME: reading protected messages (null: shown as received).</summary>
    public Application.Smime.ISmimeReader? SmimeReader { get; init; }

    /// <summary>S/MIME: certificates and keys of the accounts and correspondents (null: no S/MIME settings).</summary>
    public Application.Smime.ISmimeKeyStore? SmimeKeys { get; init; }

    /// <summary>S/MIME: what prevents signing or encrypting a message being written (null: not offered).</summary>
    public Application.Smime.ISmimeProtector? SmimeProtector { get; init; }

    /// <summary>Creating, renaming, moving and deleting folders (none when not provided: no folder menu).</summary>
    public ManageFolders? Folders { get; init; }

    /// <summary>Testing and editing the connection of an account (none when not provided: read-only servers).</summary>
    public EditAccountConnection? Connection { get; init; }

    /// <summary>Pictures of the accounts (none when not provided: the letter on the colour).</summary>
    public AccountPictures? Pictures { get; init; }

    /// <summary>The calendar (none when not provided: no Calendar page).</summary>
    public CalendarServices? Calendar { get; init; }

    /// <summary>Time zone the calendar shows (this computer's one when not provided).</summary>
    public TimeZoneInfo? CalendarZone { get; init; }

    /// <summary>Where layout choices made by hand are kept (none when not provided: they last until closing).</summary>
    public IPreferencesStore? PreferencesStore { get; init; }

    /// <summary>The welcome screen opens at start while no account exists (off when not set).</summary>
    public bool ShowsWelcome { get; init; }

    /// <summary>Which folders show their subfolders in the navigation (shared by every account section).</summary>
    public FolderExpansion Expansion { get; init; } = new();

    /// <summary>
    /// How long a move, archive, spam or delete can be undone before it is applied (zero: applied at once).
    /// </summary>
    public TimeSpan UndoWindow { get; init; } = TimeSpan.FromSeconds(8);
}

/// <summary>An action that can still be undone, and the text that says what it was.</summary>
public sealed partial class UndoOffer(string text, Action undo) : ObservableObject
{
    public string Text { get; } = text;

    /// <summary>Undoes the action; nothing happens the second time.</summary>
    [RelayCommand]
    private void Undo()
    {
        if (!_done)
        {
            _done = true;
            undo();
        }
    }

    private bool _done;
}

public enum SyncIndicator
{
    Idle,
    Syncing,
    Offline,
    Error,
}

/// <summary>Main window state: accounts, current mailbox, synchronization status and dialogs.</summary>
public sealed partial class ShellViewModel : ObservableObject, IShellFeedback, IDisposable
{
    public static readonly TimeSpan AutoSyncInterval = TimeSpan.FromMinutes(UserPreferences.DefaultMailCheckMinutes);

    private readonly ShellServices _services;
    private CancellationTokenSource? _autoSync;

    public ShellViewModel(ShellServices services)
    {
        _services = services;
        _services.Network.NetworkAvailable += OnNetworkAvailable;
        _services.Pace.Changed += OnPaceChanged;
        _services.Preferences.Changed += OnPreferencesChanged;
        _services.Actions.ServerReplied += OnServerReplied;
        if (_services.UnsubscribeWorker is { } worker)
        {
            worker.JobChanged += OnUnsubscribeJobChanged;
            worker.BatchCompleted += OnUnsubscribeBatchCompleted;
        }

        if (_services.ContactNames is { } names)
        {
            names.Changed += OnContactNamesChanged;
        }

        if (_services.Permissions is { } permissions)
        {
            permissions.Changed += OnPermissionChanged;
        }

        ApplyDownloadSettings();
        WindowTitle = services.Localizer["app.name"];
    }

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        ApplyDownloadSettings();
        DropOutdatedSettings();
        OnLayoutChanged();
        OnPropertyChanged(nameof(ShowsListPreview));
        OnPropertyChanged(nameof(ShowsTwoLinePreview));
        OnPropertyChanged(nameof(ShowsSenderPictures));
    }

    /// <summary>Where a message opens (Settings, Appearance).</summary>
    public MailLayout Layout => _services.Preferences.Current.Layout;

    /// <summary>One pane at a time: the list, or the message in its place (narrow window, list only, table).</summary>
    public bool IsSinglePane => IsNarrow || Layout is MailLayout.ListOnly or MailLayout.Table;

    /// <summary>The message opens under the list (not in a narrow window, where the panes alternate).</summary>
    public bool IsReadingBelow => !IsNarrow && Layout == MailLayout.ReadingBelow;

    /// <summary>The list shows one line per message, in columns.</summary>
    public bool IsTable => !IsNarrow && Layout == MailLayout.Table;

    /// <summary>Raised when the panes are laid out differently (layout setting or window width).</summary>
    public event EventHandler? LayoutChanged;

    partial void OnIsNarrowChanged(bool value) => OnLayoutChanged();

    private void OnLayoutChanged()
    {
        OnPropertyChanged(nameof(Layout));
        OnPropertyChanged(nameof(IsSinglePane));
        OnPropertyChanged(nameof(IsReadingBelow));
        OnPropertyChanged(nameof(IsTable));
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The list shows the beginning of each message under its subject.</summary>
    public bool ShowsListPreview => _services.Preferences.Current.Preview != PreviewLines.Off;

    /// <summary>The preview takes two lines.</summary>
    public bool ShowsTwoLinePreview => _services.Preferences.Current.Preview == PreviewLines.Two;

    /// <summary>Each row starts with the sender's picture or initial.</summary>
    public bool ShowsSenderPictures => _services.Preferences.Current.SenderPictures;

    // Accounts whose changes wait for the server (offline): said once, until the server is reached again.
    private readonly HashSet<AccountId> _changesWaiting = [];

    private void OnServerReplied(object? sender, ServerReply reply) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => UiTasks.Observe(OnServerRepliedAsync(reply)));

    /// <summary>
    /// What the server made of the changes sent in the background: refused changes were undone in the cache
    /// (the list shows them again, and says so); unreachable, they wait and are sent later.
    /// </summary>
    internal async Task OnServerRepliedAsync(ServerReply reply)
    {
        var localizer = _services.Localizer;
        if (reply.Rejected > 0)
        {
            Notify(localizer.Plural("action.rejected", reply.Rejected));
            if (Mailbox is { } mailbox)
            {
                await mailbox.RefreshFromCacheAsync(CancellationToken.None);
            }

            await RefreshAccountCountersAsync(CancellationToken.None);
        }

        if (!reply.Report.Succeeded)
        {
            if (_changesWaiting.Add(reply.AccountId))
            {
                Notify(localizer["action.queued"]);
            }

            ApplyReport(reply.Report);
        }
        else if (_changesWaiting.Remove(reply.AccountId) && _changesWaiting.Count == 0 && Sync is SyncIndicator.Offline or SyncIndicator.Error)
        {
            ApplyReport(reply.Report);
        }
    }

    /// <summary>Download settings apply at once: the next synchronization and download ahead use them.</summary>
    private void ApplyDownloadSettings()
    {
        var preferences = _services.Preferences.Current;
        _services.Sync.InitialWindowSize = preferences.SyncWindow;
        if (!preferences.DownloadAhead)
        {
            foreach (var running in _folderPrefetch.Values)
            {
                StopQuietly(running.Stop);
            }
        }
    }

    /// <summary>Set by the view: notifications are only shown when the window is not in front.</summary>
    public bool IsWindowActive { get; set; } = true;

    /// <summary>Window title with the unread count of the current inbox, e.g. "Shirmail (3)".</summary>
    [ObservableProperty]
    public partial string WindowTitle { get; set; } = string.Empty;

    public ObservableCollection<AccountItemViewModel> Accounts { get; } = [];

    public bool HasSeveralAccounts => Accounts.Count > 1;

    /// <summary>Unread messages of every INBOX, shown on the "All inboxes" entry.</summary>
    [ObservableProperty]
    public partial string AllInboxesUnreadText { get; set; } = string.Empty;

    /// <summary>The INBOX of every account in one list, newest first.</summary>
    [RelayCommand]
    private Task ShowAllInboxesAsync() => ShowUnifiedAsync(unreadOnly: false);

    /// <summary>The unread messages of every INBOX, newest first.</summary>
    [RelayCommand]
    private Task ShowUnreadEverywhereAsync() => ShowUnifiedAsync(unreadOnly: true);

    /// <summary>The flagged messages of every account (of the only one, when there is one), in every folder, newest first.</summary>
    [RelayCommand]
    private async Task ShowFlaggedEverywhereAsync()
    {
        if (Mailbox is not { } mailbox)
        {
            return;
        }

        if (HasSeveralAccounts)
        {
            await ShowUnifiedAsync(unreadOnly: false);
        }

        mailbox.FilterFlagged = true;
        await mailbox.RunSearchAsync(CancellationToken.None);
    }

    /// <summary>Sent, Drafts or Spam of every account, in one list (the unified views of the navigation).</summary>
    [RelayCommand]
    private Task ShowUnifiedFolderAsync(Domain.Mail.SpecialFolder role) => ShowUnifiedAsync(unreadOnly: false, role);

    /// <summary>The unified views can be folded away in the navigation, like an account.</summary>
    [ObservableProperty]
    public partial bool IsUnifiedExpanded { get; set; } = true;

    [RelayCommand]
    private void ToggleUnified() => IsUnifiedExpanded = !IsUnifiedExpanded;

    /// <summary>"3 accounts": what the unified views gather, next to their title in the navigation.</summary>
    public string UnifiedAccountsText => _services.Localizer.Plural("nav.unified.accounts", Accounts.Count);

    public string UnifiedTip => DisplayText.Sentences(_services.Localizer, [_services.Localizer["nav.unified.tip"], UnifiedAccountsText]);

    public string UnifiedAccessibleName => DisplayText.List(_services.Localizer, _services.Localizer["nav.views"], UnifiedAccountsText);

    /// <summary>Drafts and unread spam of every account, shown on their unified views.</summary>
    [ObservableProperty]
    public partial string UnifiedDraftsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UnifiedSpamText { get; set; } = string.Empty;

    public bool IsUnifiedSentShown => IsUnifiedRoleShown(Domain.Mail.SpecialFolder.Sent);

    public bool IsUnifiedDraftsShown => IsUnifiedRoleShown(Domain.Mail.SpecialFolder.Drafts);

    public bool IsUnifiedSpamShown => IsUnifiedRoleShown(Domain.Mail.SpecialFolder.Junk);

    private bool IsUnifiedRoleShown(Domain.Mail.SpecialFolder role) => Mailbox is { IsUnified: true, IsSearchActive: false } mailbox && mailbox.UnifiedRole == role;

    private async Task ShowUnifiedAsync(bool unreadOnly, Domain.Mail.SpecialFolder role = Domain.Mail.SpecialFolder.Inbox)
    {
        if (Mailbox is not { } mailbox || !HasSeveralAccounts)
        {
            return;
        }

        IsCalendarShown = false;
        OnNavigated();
        await mailbox.ShowUnifiedAsync([.. Accounts.Select(a => a.Account)], CancellationToken.None, role);
        mailbox.UnreadOnly = unreadOnly;
    }

    // Navigation: every account in its own section, in the accounts' order. The account shown keeps the
    // mailbox's own folder lists (selection, keyboard, drag and drop); the others list theirs, and a
    // click on one of their folders opens it directly.
    public ObservableCollection<AccountItemViewModel> AccountsBefore { get; } = [];

    public ObservableCollection<AccountItemViewModel> AccountsAfter { get; } = [];

    [ObservableProperty]
    public partial AccountItemViewModel? CurrentAccount { get; set; }

    /// <summary>The user folders of the account shown are listed under its "Folders (n)".</summary>
    [ObservableProperty]
    public partial bool ShowCurrentUserFolders { get; set; } = true;

    [RelayCommand]
    private void ToggleCurrentUserFolders() => ShowCurrentUserFolders = !ShowCurrentUserFolders;

    /// <summary>
    /// The account shown folds away like the others (its unread count then shows on its header). Each account
    /// keeps its own state: showing another account never folds it.
    /// </summary>
    public bool IsCurrentAccountExpanded => CurrentAccount?.IsExpanded ?? true;

    partial void OnCurrentAccountChanged(AccountItemViewModel? oldValue, AccountItemViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnCurrentAccountPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnCurrentAccountPropertyChanged;
        }

        OnPropertyChanged(nameof(IsCurrentAccountExpanded));
    }

    private void OnCurrentAccountPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AccountItemViewModel.IsExpanded))
        {
            OnPropertyChanged(nameof(IsCurrentAccountExpanded));
        }
    }

    /// <summary>The header of the account shown: folded, it unfolds on its inbox; unfolded, it folds.</summary>
    [RelayCommand]
    private Task ToggleCurrentAccountAsync() => CurrentAccount is { } item ? OpenAccountHeaderAsync(item) : Task.CompletedTask;

    /// <summary>
    /// The header of an account in the navigation. A folded account unfolds and shows its inbox, as if the inbox
    /// had been clicked; an unfolded one folds, and what is shown stays shown.
    /// </summary>
    [RelayCommand]
    private async Task OpenAccountHeaderAsync(AccountItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.IsExpanded)
        {
            item.IsExpanded = false;
            return;
        }

        item.IsExpanded = true;
        OnNavigated();
        if (Mailbox is { } mailbox && mailbox.Account.Id == item.Account.Id)
        {
            if (mailbox.SystemFolders.FirstOrDefault(f => f.Folder.Role == Domain.Mail.SpecialFolder.Inbox) is { } inbox && !ReferenceEquals(mailbox.SelectedFolder, inbox))
            {
                mailbox.SelectedFolder = inbox;
            }

            return;
        }

        var target = item.SystemFolders.FirstOrDefault(f => f.Folder.Role == Domain.Mail.SpecialFolder.Inbox)?.Folder.Id;
        await ShowAccountAsync(item.Account, CancellationToken.None, target);
    }

    /// <summary>A folder of any account: that account is shown, on that folder.</summary>
    [RelayCommand]
    private async Task OpenAccountFolderAsync(FolderItemViewModel? folder)
    {
        if (folder is null || Accounts.FirstOrDefault(a => a.Account.Id == folder.Folder.AccountId) is not { } item)
        {
            return;
        }

        OnNavigated();
        if (Mailbox is { } mailbox && mailbox.Account.Id == item.Account.Id)
        {
            mailbox.SelectedFolder = mailbox.SystemFolders.Concat(mailbox.UserFolders).FirstOrDefault(f => f.Folder.Id == folder.Folder.Id) ?? mailbox.SelectedFolder;
            return;
        }

        await ShowAccountAsync(item.Account, CancellationToken.None, folder.Folder.Id);
    }

    [ObservableProperty]
    public partial bool IsNavigationCollapsed { get; set; }

    /// <summary>Window narrower than the three-pane layout: list and reading pane alternate.</summary>
    [ObservableProperty]
    public partial bool IsNarrow { get; set; }

    public const double NarrowWidth = 880;
    public const double CompactWidth = 1120;

    private bool _navigationCollapsedByLayout;

    /// <summary>Adapts the layout to the window width (called by the view).</summary>
    public void OnWidthChanged(double width)
    {
        IsNarrow = width < NarrowWidth;
        if (width < CompactWidth && !IsNavigationCollapsed)
        {
            IsNavigationCollapsed = true;
            _navigationCollapsedByLayout = true;
        }
        else if (width >= CompactWidth && _navigationCollapsedByLayout)
        {
            IsNavigationCollapsed = false;
            _navigationCollapsedByLayout = false;
        }
    }

    /// <summary>Width of the message list chosen by dragging its edge (0: the width of the design).</summary>
    public double MessageListWidth => _services.Preferences.Current.MessageListWidth;

    /// <summary>Keeps the width the user gave the message list (called by the view at the end of a drag).</summary>
    public void OnMessageListResized(double width)
    {
        var preferences = (_services.Preferences.Current with { MessageListWidth = width }).Normalize();
        if (preferences.MessageListWidth == _services.Preferences.Current.MessageListWidth)
        {
            return;
        }

        _services.Preferences.Current = preferences;
        if (_services.PreferencesStore is { } store)
        {
            UiTasks.Observe(store.SaveAsync(preferences, CancellationToken.None));
        }
    }

    /// <summary>Height of the list chosen by dragging its edge when the message opens under it (0: the design's).</summary>
    public double MessageListHeight => _services.Preferences.Current.MessageListHeight;

    /// <summary>Keeps the height the user gave the list above the message (called by the view at the end of a drag).</summary>
    public void OnMessageListHeightResized(double height)
    {
        var preferences = (_services.Preferences.Current with { MessageListHeight = height }).Normalize();
        if (preferences.MessageListHeight == _services.Preferences.Current.MessageListHeight)
        {
            return;
        }

        _services.Preferences.Current = preferences;
        if (_services.PreferencesStore is { } store)
        {
            UiTasks.Observe(store.SaveAsync(preferences, CancellationToken.None));
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverlay))]
    public partial ObservableObject? Overlay { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccounts), nameof(IsMailWithAccounts), nameof(AccountInitial), nameof(AccountLabel), nameof(IsAllInboxesShown), nameof(IsUnreadEverywhereShown), nameof(IsFlaggedEverywhereShown),
        nameof(IsUnifiedSentShown), nameof(IsUnifiedDraftsShown), nameof(IsUnifiedSpamShown))]
    public partial MailboxViewModel? Mailbox { get; set; }

    private void NotifyUnifiedShown()
    {
        OnPropertyChanged(nameof(IsAllInboxesShown));
        OnPropertyChanged(nameof(IsUnreadEverywhereShown));
        OnPropertyChanged(nameof(IsFlaggedEverywhereShown));
        OnPropertyChanged(nameof(IsUnifiedSentShown));
        OnPropertyChanged(nameof(IsUnifiedDraftsShown));
        OnPropertyChanged(nameof(IsUnifiedSpamShown));
    }

    /// <summary>The "All inboxes" view is the one shown.</summary>
    public bool IsAllInboxesShown => Mailbox is { IsUnified: true, UnreadOnly: false, IsSearchActive: false, UnifiedRole: Domain.Mail.SpecialFolder.Inbox };

    /// <summary>The "Unread" view (unread messages of every inbox) is the one shown.</summary>
    public bool IsUnreadEverywhereShown => Mailbox is { IsUnified: true, UnreadOnly: true, IsSearchActive: false, UnifiedRole: Domain.Mail.SpecialFolder.Inbox };

    /// <summary>The "Flagged" view (flagged messages of every account) is the one shown.</summary>
    public bool IsFlaggedEverywhereShown => Mailbox is { IsUnified: true, IsSearchActive: true, FilterFlagged: true, FilterUnread: false, FilterAttachments: false } mailbox
        && string.IsNullOrWhiteSpace(mailbox.SearchText);

    partial void OnMailboxChanged(MailboxViewModel? oldValue, MailboxViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnMailboxPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnMailboxPropertyChanged;
        }
    }

    private void OnMailboxPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MailboxViewModel.IsUnified) or nameof(MailboxViewModel.UnreadOnly) or nameof(MailboxViewModel.IsSearchActive)
            or nameof(MailboxViewModel.FilterFlagged) or nameof(MailboxViewModel.SearchText) or nameof(MailboxViewModel.UnifiedRole))
        {
            NotifyUnifiedShown();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSyncing), nameof(HasStatusMessage), nameof(IsOffline), nameof(IsError), nameof(IsInformation))]
    public partial SyncIndicator Sync { get; set; }

    public bool IsOffline => Sync == SyncIndicator.Offline;

    public bool IsError => Sync == SyncIndicator.Error;

    public bool IsInformation => Sync is SyncIndicator.Idle or SyncIndicator.Syncing;

    /// <summary>How long a short notification stays visible.</summary>
    public static readonly TimeSpan NotificationDuration = TimeSpan.FromSeconds(8);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string StatusMessage { get; set; } = string.Empty;

    public bool HasOverlay => Overlay is not null;

    public bool HasAccounts => Mailbox is not null;

    public bool IsSyncing => Sync == SyncIndicator.Syncing;

    public bool HasStatusMessage => StatusMessage.Length > 0;

    public string AccountInitial => Mailbox is null ? string.Empty : Services.DisplayFormat.Initial(Mailbox.Account.Label, _services.Localizer.Culture);

    public string AccountLabel => Mailbox?.Account.EmailAddress ?? string.Empty;

    /// <summary>Loads accounts and shows cached mail immediately, then synchronizes in the background.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        // A crash while sending leaves messages whose delivery is unknown: never resend them silently.
        await _services.Outbox.RecoverInterruptedAsync(cancellationToken);
        await _services.Expansion.AttachAsync(_services.Mail, cancellationToken);
        StartupTimeline.Mark("local data opened");
        await ReloadAccountsAsync(null, cancellationToken);
        StartupTimeline.Mark("first synchronization done");
        if (_services.ShowsWelcome && !HasAccounts && Overlay is null)
        {
            ShowWelcome();
        }

        StartAutoSync();
        StartUnsubscribeQueue();
        StartUpdateWatch();
        UiTasks.Observe(RefreshAccountPicturesAsync(force: false, CancellationToken.None));
    }

    // ---- New versions of Shirmail: looked for in the background, shown in the navigation when there is one ----

    private CancellationTokenSource? _updateWatch;

    /// <summary>The new version of Shirmail (null: this copy does not look for one).</summary>
    public UpdateViewModel? Updates => _services.Updates;

    private void StartUpdateWatch()
    {
        if (_services.Updates is not { } updates || _updateWatch is not null)
        {
            return;
        }

        updates.QuitRequested += (_, _) => Quit();
        updates.PageRequested += (_, page) => OpenWebRequested?.Invoke(this, page);
        _updateWatch = new CancellationTokenSource();
        UiTasks.Observe(WatchUpdatesAsync(updates, _updateWatch.Token));
    }

    private static async Task WatchUpdatesAsync(UpdateViewModel updates, CancellationToken cancellationToken)
    {
        try
        {
            await updates.WatchAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shirmail is closing.
        }
    }

    /// <summary>The Updates group of the settings, from the navigation.</summary>
    [RelayCommand]
    private Task OpenUpdatesAsync() => OpenSettingsAsync(SettingsSection.General);

    // ---- Background queue of unsubscribes: goes on with the window closed, picks up again at the next start ----

    private CancellationTokenSource? _unsubscribeQueue;

    private void StartUnsubscribeQueue()
    {
        if (_services.UnsubscribeWorker is not { } worker || _unsubscribeQueue is not null)
        {
            return;
        }

        _unsubscribeQueue = new CancellationTokenSource();
        var token = _unsubscribeQueue.Token;
        UiTasks.Observe(Task.Run(async () =>
        {
            try
            {
                await worker.RunAsync(token);
            }
            catch (OperationCanceledException)
            {
                // Shirmail is closing: what is left stays on disk for the next start.
            }
        }, CancellationToken.None));
    }

    private void OnUnsubscribeJobChanged(object? sender, UnsubscribeJob job) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => (Overlay as SubscriptionsViewModel)?.OnJobChanged(job));

    private void OnUnsubscribeBatchCompleted(object? sender, UnsubscribeBatchResult result) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // The window still open shows the result itself; closed (or Shirmail restarted): a notification.
            if (Overlay is SubscriptionsViewModel page && page.Account.Id == result.AccountId)
            {
                page.OnBatchCompleted(result);
            }
            else
            {
                ShowToast(SubscriptionsViewModel.Toast(result, _services.Localizer, Accounts.FirstOrDefault(a => a.Account.Id == result.AccountId)?.Account.EmailAddress));
            }

            UiTasks.Observe(AfterCleanupAsync(CancellationToken.None));
        });

    public void Dispose()
    {
        if (!_lifetime.IsCancellationRequested)
        {
            _lifetime.Cancel();
        }

        DisposeCalendar();
        _services.Network.NetworkAvailable -= OnNetworkAvailable;
        _services.Pace.Changed -= OnPaceChanged;
        _services.Preferences.Changed -= OnPreferencesChanged;
        DropReadySettings();
        _services.Actions.ServerReplied -= OnServerReplied;
        if (_services.ContactNames is { } names)
        {
            names.Changed -= OnContactNamesChanged;
        }

        if (_services.Permissions is { } permissions)
        {
            permissions.Changed -= OnPermissionChanged;
        }

        if (_services.UnsubscribeWorker is { } worker)
        {
            worker.JobChanged -= OnUnsubscribeJobChanged;
            worker.BatchCompleted -= OnUnsubscribeBatchCompleted;
        }

        _unsubscribeQueue?.Cancel();
        _unsubscribeQueue?.Dispose();
        _unsubscribeQueue = null;
        _updateWatch?.Cancel();
        _updateWatch?.Dispose();
        _updateWatch = null;
        _autoSync?.Cancel();
        _autoSync?.Dispose();
        _autoSync = null;
        _watchers?.Cancel();
        _watchers?.Dispose();
        _watchers = null;
        foreach (var running in _folderPrefetch.Values)
        {
            StopQuietly(running.Stop);
        }

        _folderPrefetch.Clear();
        foreach (var window in MessageWindows.ToList())
        {
            window.Dispose();
        }

        MessageWindows.Clear();
        foreach (var window in EventWindows.ToList())
        {
            window.Dispose();
        }

        EventWindows.Clear();
        (Overlay as IDisposable)?.Dispose();
        Overlay = null;
        Toast = null;
        Undo = null;
        foreach (var account in Accounts)
        {
            account.Detach();
        }

        foreach (var popup in _popups?.Items.ToList() ?? [])
        {
            popup.Dispose();
        }

        // Released, but still the one shown: the window being closed keeps its bindings until the end.
        Mailbox?.Dispose();
    }

    [RelayCommand]
    private void ToggleNavigation()
    {
        IsNavigationCollapsed = !IsNavigationCollapsed;
        _navigationCollapsedByLayout = false;
    }

    /// <summary>Raised to ask the view to move keyboard focus to the search field.</summary>
    public event EventHandler? SearchFocusRequested;

    [RelayCommand]
    private void FocusSearch() => SearchFocusRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenAddAccount() => OpenAddAccount(null, fromWelcome: false);

    /// <summary>"Add account": the provider is chosen first, on the same screen as the first start.</summary>
    [RelayCommand]
    private void AddAccount() => ShowWelcome(isFirstAccount: !HasAccounts);

    /// <summary>
    /// The welcome screen (no account yet): what Shirmail is, and how to add the first account. Closing the
    /// account form without adding one comes back here.
    /// </summary>
    public void ShowWelcome(bool isFirstAccount = true)
    {
        var welcome = new WelcomeViewModel(_services.Localizer, SetLanguage, isFirstAccount);
        welcome.CloseRequested += (_, _) => RemoveOverlay(welcome);
        welcome.Chosen += (_, choice) => OpenAddAccount(WelcomeViewModel.ProviderOf(choice), fromWelcome: true);
        Overlay = welcome;
    }

    /// <summary>The interface language chosen outside Settings (the welcome screen), applied and kept.</summary>
    private void SetLanguage(string code)
    {
        var applied = _services.Localizer.SetLanguage(code);
        var preferences = (_services.Preferences.Current with { Language = applied }).Normalize();
        _services.Preferences.Current = preferences;
        if (_services.PreferencesStore is { } store)
        {
            UiTasks.Observe(store.SaveAsync(preferences, CancellationToken.None));
        }
    }

    /// <summary>The account form; with a provider, its sign-in in the browser starts at once.</summary>
    private void OpenAddAccount(Domain.Accounts.OAuthProvider? provider, bool fromWelcome)
    {
        var dialog = _services.CreateAddAccount();
        dialog.CloseRequested += (_, _) =>
        {
            RemoveOverlay(dialog);
            if (fromWelcome && Overlay is null)
            {
                ShowWelcome(isFirstAccount: !HasAccounts);
            }
        };
        dialog.AccountAdded += (_, account) =>
        {
            RemoveOverlay(dialog);
            CloseNewAccountToAssistants(account.Id);
            UiTasks.Observe(ReloadAccountsAsync(account.Id, CancellationToken.None));
        };
        Overlay = dialog;
        if (provider is { } signIn)
        {
            dialog.SignInWithProviderCommand.Execute(signIn);
        }
    }

    /// <summary>
    /// An account added while assistants are let in starts closed to them: what was allowed was allowed for the
    /// accounts there at the time, and the user opens the new one in the settings if wanted.
    /// </summary>
    internal void CloseNewAccountToAssistants(AccountId accountId)
    {
        var current = _services.Preferences.Current;
        if (!current.AssistantsEnabled || current.AssistantAccountLimits.Any(l => l.Account == accountId.Value))
        {
            return;
        }

        var preferences = (current with { AssistantAccountLimits = [.. current.AssistantAccountLimits, new AssistantAccountLimit(accountId.Value, null)] }).Normalize();
        _services.Preferences.Current = preferences;
        if (_services.PreferencesStore is { } store)
        {
            UiTasks.Observe(store.SaveAsync(preferences, CancellationToken.None));
        }

        Notify(_services.Localizer.Format("assistants.newAccount.closed", ("account", Accounts.FirstOrDefault(a => a.Account.Id == accountId)?.Account.EmailAddress ?? string.Empty)));
    }

    [RelayCommand(CanExecute = nameof(HasAccounts))]
    private void NewMessage()
    {
        if (Mailbox is { } mailbox)
        {
            OpenCompose(_services.Composer.CreateNew(mailbox.Account), ComposeKind.New);
        }
    }

    /// <summary>
    /// The refresh button and F5: synchronizes now, the list showing that it is loading (an automatic pass already
    /// running is awaited, then the list is read again, so a click is never lost).
    /// </summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (Mailbox is not { } mailbox)
        {
            return;
        }

        mailbox.IsRefreshing = true;
        try
        {
            if (SyncNowCommand.ExecutionTask is { IsCompleted: false } running)
            {
                await running;
            }

            if (SyncNowCommand.CanExecute(null))
            {
                await SyncNowCommand.ExecuteAsync(null);
            }
        }
        finally
        {
            mailbox.IsRefreshing = false;
        }
    }

    /// <summary>Synchronizes the current folder with the server and refreshes the views from the cache.</summary>
    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task SyncNowAsync(CancellationToken cancellationToken)
    {
        if (Mailbox is not { } mailbox)
        {
            return;
        }

        // A banner of a failed or offline pass goes with the new attempt; the notice of an action just done stays its time.
        var clearsBanner = !IsInformation;
        Sync = SyncIndicator.Syncing;
        if (clearsBanner)
        {
            StatusMessage = string.Empty;
        }

        SyncReport report;
        var unifiedNew = new List<(Account Account, SortedSyncReport Sorted)>();

        // Nothing cached yet (an account just added): show each step as soon as it is saved.
        var firstDownload = !mailbox.IsUnified && mailbox.SystemFolders.Count == 0 && mailbox.UserFolders.Count == 0;
        mailbox.IsFirstDownload = firstDownload;
        var progress = firstDownload ? new Progress<SyncProgress>(p => UiTasks.Observe(ShowFirstDownloadAsync(mailbox, p, cancellationToken))) : null;
        try
        {
            if (mailbox.IsUnified)
            {
                // Every INBOX shown: the accounts synchronize in parallel (each with its own server);
                // the first failure, in account order, is reported.
                // Sent, Drafts or Spam of every account shown: each one is read with its inbox.
                var accounts = Accounts.Select(a => a.Account).ToList();
                var shown = mailbox.UnifiedRole == Domain.Mail.SpecialFolder.Inbox
                    ? new Dictionary<AccountId, Domain.Mail.FolderId>()
                    : mailbox.UnifiedFolders.ToDictionary(f => f.Value.Id, f => f.Key);
                var results = await Task.WhenAll(accounts.Select(account => SendAndSyncAsync(account.Id, shown.TryGetValue(account.Id, out var folder) ? folder : null, null, cancellationToken)));
                unifiedNew.AddRange(accounts.Zip(results, (account, result) => (account, result)));
                foreach (var (account, result) in accounts.Zip(results))
                {
                    RecordHealth(account.Id, result.Report);
                }

                report = results.Select(r => r.Report).FirstOrDefault(r => !r.Succeeded) ?? new SyncReport(SyncStatus.Success);
            }
            else
            {
                var sorted = await SendAndSyncAsync(mailbox.Account.Id, mailbox.SelectedFolder?.Folder.Id, progress, cancellationToken);
                report = sorted.Report;
                unifiedNew.Add((mailbox.Account, sorted));
                RecordHealth(mailbox.Account.Id, report);
            }
        }
        catch (OperationCanceledException)
        {
            mailbox.IsFirstDownload = false;

            // Another account may be synchronizing by now: its indicator is not this pass's to reset.
            if (ReferenceEquals(mailbox, Mailbox))
            {
                Sync = SyncIndicator.Idle;
            }

            return;
        }

        mailbox.IsFirstDownload = false;

        if (!ReferenceEquals(mailbox, Mailbox))
        {
            // Another account is shown by now: the new mail of this one is told all the same.
            foreach (var (account, sorted) in unifiedNew)
            {
                await NotifyNewMessagesAsync(account, sorted, cancellationToken);
            }

            return;
        }

        ApplyReport(report);
        if (report.Succeeded)
        {
            Volatile.Write(ref _consecutiveFailures, 0);
        }
        else
        {
            Interlocked.Increment(ref _consecutiveFailures);
        }

        await mailbox.RefreshFromCacheAsync(cancellationToken);
        await mailbox.Unsent.RefreshAsync(cancellationToken);
        await RefreshAccountCountersAsync(cancellationToken);
        foreach (var (account, sorted) in unifiedNew)
        {
            await NotifyNewMessagesAsync(account, sorted, cancellationToken);
            Prefetch(account.Id);
        }
    }

    /// <summary>A step of a first download: the folders, then each page of the folder shown, appear at once.</summary>
    private async Task ShowFirstDownloadAsync(MailboxViewModel mailbox, SyncProgress progress, CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(mailbox, Mailbox) || !mailbox.IsFirstDownload)
        {
            return;
        }

        if (progress.Step == SyncStep.MessagesSaved)
        {
            mailbox.FirstDownloadSaved = progress.Saved;
            mailbox.FirstDownloadTotal = progress.Total;
        }

        // Pages arrive faster than the list reads them: one refresh at a time, the latest pages in the next one.
        cancellationToken.ThrowIfCancellationRequested();
        await mailbox.RefreshSoon();
    }

    internal void ApplyReport(SyncReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var localizer = _services.Localizer;
        (Sync, StatusMessage) = report.Status switch
        {
            // Success lifts the banner of a failure; the notice of an action just done is not a banner and stays its time.
            SyncStatus.Success => (SyncIndicator.Idle, IsInformation ? StatusMessage : string.Empty),
            SyncStatus.ServerError when report.ServerOutcome is ProbeOutcome.Unreachable or ProbeOutcome.Timeout =>
                (SyncIndicator.Offline, localizer["sync.offline"]),
            SyncStatus.ServerError => (SyncIndicator.Error, localizer.Format("sync.error", ("reason", localizer[$"probe.outcome.{report.ServerOutcome}"]))),
            _ => (SyncIndicator.Error, localizer[$"sync.status.{report.Status}"]),
        };
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>What the Stacks page needs from the shell: the accounts, the mail view, the editor and the settings.</summary>
public interface IStacksHost
{
    IReadOnlyList<Account> StackAccounts { get; }

    /// <summary>Shows a message in the mail view, selected (its account and folder opened).</summary>
    Task OpenStackMessageAsync(AccountId accountId, FolderId folderId, MessageKey key);

    /// <summary>Mail rules are available: a stack of one sender offers a rule for it.</summary>
    bool CanCreateStackRule { get; }

    /// <summary>The Rules page of an account, a new rule for this sender.</summary>
    Task CreateStackRuleAsync(AccountId accountId, string sender);

    /// <summary>The Clean-up window (senders, subscriptions, old and large mail).</summary>
    bool CanOpenStackCleanup { get; }

    /// <summary>Opens Clean-up on an account, and on one of its senders when the stack is one.</summary>
    Task OpenStackCleanupAsync(AccountId accountId, string? sender);

    /// <summary>Opens a new message to this address, from this account.</summary>
    void WriteTo(AccountId accountId, string address);

    Task OpenSettingsAsync(SettingsSection? section);

    Task<bool> ConfirmAsync(string title, string message, string confirm, bool destructive);

    /// <summary>A confirmation with a check box: null when refused, otherwise whether the box was checked.</summary>
    Task<bool?> ConfirmWithOptionAsync(string title, Func<bool, string> message, string optionLabel, bool optionChecked, string confirmLabel, bool destructive);

    void Notify(string message);

    /// <summary>The mail changed here (read, archived, deleted): the mail view and its counters follow.</summary>
    Task RefreshAfterStackChangeAsync();

    /// <summary>Leaves the Stacks page for the mail view.</summary>
    void LeaveStacks();

    /// <summary>A folder can be created from "Move all to".</summary>
    bool CanCreateFolder { get; }

    /// <summary>Asks for a new folder of the account and creates it: the folder, or null when refused or failed.</summary>
    Task<MailFolder?> CreateFolderAsync(AccountId accountId);
}

/// <summary>
/// The Stacks page: the messages already on this device grouped by sender, organization, kind of mail, address,
/// list, account or attachments; the stack that received the newest message first. Grouping happens here, from
/// the local cache: the page says how much of the mailbox that is, and how to download more.
/// </summary>
public sealed partial class StacksViewModel : ObservableObject, IDisposable
{
    /// <summary>Older messages listed per folder by "Download older messages".</summary>
    public const int OlderBatch = 1000;

    private readonly IStacksHost _host;
    private readonly MailQueries _mail;
    private readonly MessageActions _actions;
    private readonly SynchronizeAccount _sync;
    private readonly PreferencesSession _preferences;
    private readonly IPreferencesStore? _store;
    private readonly Localizer _localizer;
    private readonly TimeProvider _time;
    private readonly SenderLists? _senders;
    private readonly ContactNames? _contacts;
    private IReadOnlyList<MessageStack> _stacks = [];
    private IReadOnlyList<MailFolder> _folders = [];
    private StackQuery? _query;
    private StackCoverage _coverage = new(0, 0);
    private string? _wantedKey;
    private CancellationTokenSource? _loading;
    private bool _applying;

    public StacksViewModel(IStacksHost host, MailQueries mail, MessageActions actions, SynchronizeAccount sync, PreferencesSession preferences,
        IPreferencesStore? store, Localizer localizer, TimeProvider time, SenderLists? senders = null, ContactNames? contacts = null)
    {
        _senders = senders;
        _contacts = contacts;
        _host = host;
        _mail = mail;
        _actions = actions;
        _sync = sync;
        _preferences = preferences;
        _store = store;
        _localizer = localizer;
        _time = time;
        GroupingOptions = [.. Enum.GetValues<StackGrouping>().Select(g => new OptionItem<StackGrouping>(g, $"stacks.by.{g}", localizer)
        {
            Icon = GroupingIcon(g),
            DescriptionKey = $"stacks.by.{g}.text",
        })];
        OrderOptions = [.. Enum.GetValues<StackOrder>().Select(o => new OptionItem<StackOrder>(o, $"stacks.order.{o}", localizer))];
        ScopeOptions = [.. Enum.GetValues<StackScope>().Select(s => new OptionItem<StackScope>(s, $"stacks.scope.{s}", localizer))];
        PeriodOptions = [.. Enum.GetValues<StackPeriod>().Select(p => new OptionItem<StackPeriod>(p, $"stacks.period.{p}", localizer))];
        var current = preferences.Current;
        _applying = true;
        SelectedGrouping = GroupingOptions.First(o => o.Value == current.StacksGrouping);
        SelectedOrder = OrderOptions.First(o => o.Value == current.StacksSort);
        SelectedScope = ScopeOptions.First(o => o.Value == current.StacksScope);
        SelectedPeriod = PeriodOptions[0];
        _applying = false;
        RefreshAccountOptions();
        _localizer.PropertyChanged += OnLanguageChanged;
    }

    public IReadOnlyList<OptionItem<StackGrouping>> GroupingOptions { get; }

    /// <summary>Whose mail is grouped: every account, or one of them (shown when there are several).</summary>
    public ObservableCollection<OptionItem<Guid?>> AccountOptions { get; } = [];

    [ObservableProperty]
    public partial OptionItem<Guid?>? SelectedAccount { get; set; }

    /// <summary>Several accounts: the page says whose mail it groups and lets the user pick.</summary>
    public bool HasSeveralAccounts => AccountOptions.Count > 2;

    /// <summary>
    /// Lists "All accounts" then every account, again only when the accounts changed, and selects the one remembered
    /// (every account when it is no longer there).
    /// </summary>
    private void RefreshAccountOptions()
    {
        var accounts = _host.StackAccounts;
        if (AccountOptions.Count == accounts.Count + 1 && accounts.Select(a => (Guid?)a.Id.Value).SequenceEqual(AccountOptions.Skip(1).Select(o => o.Value)))
        {
            return;
        }

        var wanted = SelectedAccount?.Value ?? _preferences.Current.StacksAccount;
        _applying = true;
        try
        {
            foreach (var option in AccountOptions)
            {
                option.Dispose();
            }

            AccountOptions.Clear();
            AccountOptions.Add(new OptionItem<Guid?>(null, "stacks.account.all", _localizer));
            foreach (var account in accounts)
            {
                var address = account.EmailAddress;
                AccountOptions.Add(new OptionItem<Guid?>(account.Id.Value, string.Empty, _localizer, _ => address));
            }

            SelectedAccount = AccountOptions.FirstOrDefault(o => o.Value == wanted) ?? AccountOptions[0];
        }
        finally
        {
            _applying = false;
        }

        OnPropertyChanged(nameof(HasSeveralAccounts));
    }

    public IReadOnlyList<OptionItem<StackOrder>> OrderOptions { get; }

    public IReadOnlyList<OptionItem<StackScope>> ScopeOptions { get; }

    public IReadOnlyList<OptionItem<StackPeriod>> PeriodOptions { get; }

    [ObservableProperty]
    public partial OptionItem<StackGrouping>? SelectedGrouping { get; set; }

    [ObservableProperty]
    public partial OptionItem<StackOrder>? SelectedOrder { get; set; }

    [ObservableProperty]
    public partial OptionItem<StackScope>? SelectedScope { get; set; }

    [ObservableProperty]
    public partial OptionItem<StackPeriod>? SelectedPeriod { get; set; }

    [ObservableProperty]
    public partial bool UnreadOnly { get; set; }

    public ObservableCollection<StackItemViewModel> Stacks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial StackItemViewModel? SelectedStack { get; set; }

    /// <summary>The card of a stack lists its messages and senders: they are read when it opens.</summary>
    partial void OnSelectedStackChanged(StackItemViewModel? value)
    {
        if (value is { HasDetails: false } && _query is { } query)
        {
            UiTasks.Observe(LoadDetailsAsync(value, query));
        }
    }

    private async Task LoadDetailsAsync(StackItemViewModel item, StackQuery query)
    {
        var details = await _mail.GetStackDetailsAsync(query, item.Stack.Key, StackItemViewModel.MessagesShown, StackItemViewModel.SendersShown, CancellationToken.None);
        item.Accounts = [.. details.Accounts.Select(id => new StackAccountItem(id, query.AccountAddresses.GetValueOrDefault(id, string.Empty),
            new AsyncRelayCommand(() => CreateRuleAsync(item, id)), new AsyncRelayCommand(() => OpenCleanupAsync(item, id))))];
        item.MoveAccounts = await MoveAccountsAsync(item, details.Accounts, query);
        item.Show(details);
    }

    public bool HasSelection => SelectedStack is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasLoaded { get; private set; }

    /// <summary>Nothing to group (or nothing left after the filters).</summary>
    public bool IsEmpty => HasLoaded && !IsLoading && Stacks.Count == 0;

    /// <summary>Under the title: how many stacks, of what.</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    /// <summary>How much of the mailbox the page groups: what is on this device, of what the server holds.</summary>
    [ObservableProperty]
    public partial string CoverageText { get; private set; } = string.Empty;

    /// <summary>Some messages of these folders are still only on the server.</summary>
    [ObservableProperty]
    public partial bool HasMoreOnServer { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadOlderCommand))]
    public partial bool IsLoadingOlder { get; private set; }

    /// <summary>Messages cached before their kind was kept, still to be sorted by the next synchronizations.</summary>
    [ObservableProperty]
    public partial string UnsortedText { get; private set; } = string.Empty;

    public string Subtitle => SelectedGrouping is { } g ? _localizer[$"stacks.by.{g.Value}.text"] : string.Empty;

    /// <summary>The grouping chip: "By sender", "By organization"...</summary>
    public string GroupingChipText => _localizer[$"stacks.chip.{SelectedGrouping?.Value ?? StackGrouping.Sender}"];

    [RelayCommand]
    private void ToggleUnread() => UnreadOnly = !UnreadOnly;

    /// <summary>Back to the list (narrow window, where the card takes the whole page).</summary>
    [RelayCommand]
    private void CloseStack() => SelectedStack = null;

    /// <summary>Back to the mail view (the close button of the page).</summary>
    [RelayCommand]
    private void Leave() => _host.LeaveStacks();

    /// <summary>Escape: closes the stack's card if one is open, otherwise leaves the page.</summary>
    public void Escape()
    {
        if (SelectedStack is not null)
        {
            SelectedStack = null;
        }
        else
        {
            _host.LeaveStacks();
        }
    }

    /// <summary>Reads the cache again and groups it (shown the first time, and after each change).</summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        var current = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _loading, current);
        if (previous is not null)
        {
            await previous.CancelAsync();
            previous.Dispose();
        }

        var token = current.Token;
        IsLoading = true;
        try
        {
            RefreshAccountOptions();
            var scope = SelectedScope?.Value ?? StackScope.Inboxes;
            var chosen = SelectedAccount?.Value;
            var accounts = _host.StackAccounts.Select(a => a.Id).Where(id => chosen is null || id.Value == chosen).ToHashSet();
            var folders = (await _mail.GetAllFoldersAsync(token)).Where(f => accounts.Contains(f.AccountId) && f.IsSelectable && InScope(f, scope)).ToList();
            var now = _time.GetUtcNow();
            var grouping = SelectedGrouping?.Value ?? StackGrouping.Sender;
            var query = new StackQuery([.. folders.Select(f => f.Id)], grouping, _host.StackAccounts.ToDictionary(a => a.Id, a => a.EmailAddress), now)
            {
                Since = (SelectedPeriod?.Value ?? StackPeriod.Any) switch
                {
                    StackPeriod.Week => now.AddDays(-7),
                    StackPeriod.Month => now.AddMonths(-1),
                    StackPeriod.Year => now.AddYears(-1),
                    _ => null,
                },
                UnreadOnly = UnreadOnly,
            };
            var pinned = _preferences.Current.PinnedStacks.ToHashSet(StringComparer.Ordinal);
            var stacks = await _mail.GetStacksAsync(query, SelectedOrder?.Value ?? StackOrder.Count, pinned, token);
            var coverage = await _mail.GetStackCoverageAsync(query.Folders, token);
            token.ThrowIfCancellationRequested();
            _folders = folders;
            _query = query;
            _stacks = stacks;
            _coverage = coverage;
            Show();
            HasLoaded = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    private static bool InScope(MailFolder folder, StackScope scope) => scope switch
    {
        StackScope.Inboxes => folder.Role == SpecialFolder.Inbox,
        _ => folder.Role is not (SpecialFolder.Sent or SpecialFolder.Drafts or SpecialFolder.Trash or SpecialFolder.Junk),
    };

    /// <summary>The contacts of the device changed: the stacks shown are named again.</summary>
    public void RefreshNames()
    {
        if (_stacks.Count > 0)
        {
            Show();
        }
    }

    /// <summary>Lists the stacks read, keeping the stack shown when it is still there.</summary>
    private void Show()
    {
        var now = _query?.Now ?? _time.GetUtcNow();
        var grouping = _query?.Grouping ?? StackGrouping.Sender;
        var names = _host.StackAccounts.ToDictionary(a => a.Id, a => a.DisplayName);
        var selectedKey = _wantedKey ?? SelectedStack?.Stack.PinKey;
        _wantedKey = null;
        Stacks.Clear();
        foreach (var stack in _stacks)
        {
            Stacks.Add(new StackItemViewModel(stack, _localizer, now, names, SelectedOrder?.Value ?? StackOrder.Count, _contacts));
        }

        SelectedStack = Stacks.FirstOrDefault(s => s.Stack.PinKey == selectedKey);
        Summary = _localizer.Plural($"stacks.summary.{grouping}", _stacks.Count);
        if (HasSeveralAccounts && SelectedAccount is { } account)
        {
            Summary = _localizer.Format("stacks.summary.account", ("summary", Summary), ("account", account.Label));
        }
        var cached = _coverage.Messages;
        var onServer = _folders.Sum(f => (long)f.TotalCount);
        HasMoreOnServer = onServer > cached;
        CoverageText = HasMoreOnServer
            ? _localizer.Format("stacks.coverage.partial", ("cached", cached.ToString("N0", _localizer.Culture)), ("total", onServer.ToString("N0", _localizer.Culture)))
            : _localizer.Plural("stacks.coverage.all", cached);
        var unsorted = grouping is StackGrouping.Kind or StackGrouping.MailingList ? _coverage.Unsorted : 0;
        UnsortedText = unsorted > 0 ? _localizer.Plural("stacks.unsorted", unsorted) : string.Empty;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(GroupingChipText));
    }

    partial void OnSelectedGroupingChanged(OptionItem<StackGrouping>? value) => OnFilterChanged(p => p with { StacksGrouping = value?.Value ?? StackGrouping.Sender });

    partial void OnSelectedOrderChanged(OptionItem<StackOrder>? value) => OnFilterChanged(p => p with { StacksSort = value?.Value ?? StackOrder.Count });

    partial void OnSelectedPeriodChanged(OptionItem<StackPeriod>? value) => OnFilterChanged(null);

    partial void OnSelectedAccountChanged(OptionItem<Guid?>? value) => OnFilterChanged(p => p with { StacksAccount = value?.Value });

    partial void OnUnreadOnlyChanged(bool value) => OnFilterChanged(null);

    partial void OnSelectedScopeChanged(OptionItem<StackScope>? value)
    {
        if (_applying)
        {
            return;
        }

        Save(p => p with { StacksScope = value?.Value ?? StackScope.Inboxes });
        UiTasks.Observe(LoadAsync());
    }

    private void OnFilterChanged(Func<UserPreferences, UserPreferences>? change)
    {
        if (_applying)
        {
            return;
        }

        if (change is not null)
        {
            Save(change);
        }

        if (HasLoaded)
        {
            UiTasks.Observe(LoadAsync());
        }
    }

    private void Save(Func<UserPreferences, UserPreferences> change)
    {
        var preferences = change(_preferences.Current).Normalize();
        _preferences.Current = preferences;
        if (_store is { } store)
        {
            UiTasks.Observe(store.SaveAsync(preferences, CancellationToken.None));
        }
    }

    /// <summary>Lists older messages of every folder read here (headers only), then groups again.</summary>
    [RelayCommand(CanExecute = nameof(CanLoadOlder))]
    private async Task LoadOlderAsync()
    {
        IsLoadingOlder = true;
        try
        {
            var failed = false;
            var added = 0;
            foreach (var folder in _folders.Where(f => f.TotalCount > 0))
            {
                var (report, count, _) = await _sync.LoadOlderAsync(folder.AccountId, folder.Id, OlderBatch, CancellationToken.None);
                failed |= report.Status != SyncStatus.Success;
                added += count;
            }

            _host.Notify(failed && added == 0
                ? _localizer["stacks.older.failed"]
                : _localizer.Plural("stacks.older.done", added));
            await LoadAsync();
        }
        finally
        {
            IsLoadingOlder = false;
        }
    }

    private bool CanLoadOlder() => !IsLoadingOlder;

    /// <summary>The setting of how many messages a folder lists the first time (Settings, Downloads).</summary>
    [RelayCommand]
    private Task OpenDownloadSettingsAsync() => _host.OpenSettingsAsync(SettingsSection.Downloads);

    [RelayCommand]
    private void TogglePin(StackItemViewModel? item)
    {
        if ((item ?? SelectedStack) is not { } stack)
        {
            return;
        }

        var key = stack.Stack.PinKey;
        var pinned = _preferences.Current.PinnedStacks.ToList();
        if (!pinned.Remove(key))
        {
            pinned.Insert(0, key);
        }

        Save(p => p with { PinnedStacks = pinned });
        _stacks = MessageStacks.Arrange(_stacks, SelectedOrder?.Value ?? StackOrder.Count, pinned.ToHashSet(StringComparer.Ordinal), _query?.AccountAddresses ?? new Dictionary<AccountId, string>());
        Show();
    }

    [RelayCommand]
    private async Task MarkAllReadAsync()
    {
        if (SelectedStack is not { } stack)
        {
            return;
        }

        var unread = (await TargetsAsync(stack)).Where(m => !m.Flags.HasFlag(MessageMarks.Seen)).GroupBy(m => m.AccountId).ToList();
        var watch = _actions.WatchServer([.. unread.Select(g => g.Key)]);
        var marked = 0;
        foreach (var group in unread)
        {
            var result = await _actions.MarkReadAsync(group.Key, [.. group.Select(m => m.Key)], true, CancellationToken.None);
            marked += result.Succeeded ? group.Count() : 0;
        }

        if (marked > 0)
        {
            NotifyChange(_localizer.Plural("stacks.markedRead", marked), watch);
        }
        else
        {
            _host.Notify(_localizer["stacks.markedRead.none"]);
        }

        await AfterChangeAsync();
    }

    [RelayCommand]
    private async Task ArchiveAllAsync()
    {
        if (SelectedStack is not { } stack)
        {
            return;
        }

        var archived = 0;
        var toArchive = (await TargetsAsync(stack)).Where(m => !IsInRole(m, SpecialFolder.Archive)).GroupBy(m => m.AccountId).ToList();
        var watch = _actions.WatchServer([.. toArchive.Select(g => g.Key)]);
        foreach (var group in toArchive)
        {
            var result = await _actions.ArchiveAsync(group.Key, [.. group.Select(m => m.Key)], CancellationToken.None);
            archived += result.Succeeded ? group.Count() : 0;
        }

        if (archived > 0)
        {
            NotifyChange(_localizer.Plural("stacks.archived", archived), watch);
        }
        else
        {
            _host.Notify(_localizer["action.noTarget.Archive"]);
        }

        await AfterChangeAsync();
    }

    [RelayCommand]
    private async Task DeleteAllAsync()
    {
        if (SelectedStack is not { } stack)
        {
            return;
        }

        // Nothing is deleted for good from here: what is already in the Trash stays there, and starred messages
        // are kept unless the user says otherwise in the confirmation.
        var outside = (await TargetsAsync(stack)).Where(m => !IsInRole(m, SpecialFolder.Trash)).ToList();
        var starred = outside.Count(m => m.Flags.HasFlag(MessageMarks.Flagged));
        if (outside.Count == 0)
        {
            _host.Notify(_localizer["stacks.delete.none"]);
            return;
        }

        var addresses = _host.StackAccounts.ToDictionary(a => a.Id, a => a.EmailAddress);
        List<IGrouping<AccountId, StackTarget>> Groups(bool keepStarred) =>
            [.. outside.Where(m => !keepStarred || !m.Flags.HasFlag(MessageMarks.Flagged)).GroupBy(m => m.AccountId)];
        string Text(bool keepStarred)
        {
            var kept = Groups(keepStarred);
            var lines = new List<string> { _localizer.Plural("stacks.delete.message", kept.Sum(g => g.Count())) };
            if (kept.Count > 1)
            {
                lines.AddRange(kept.Select(g => _localizer.Plural("stacks.delete.account", g.Count(), ("account", addresses.GetValueOrDefault(g.Key, string.Empty)))));
            }

            if (keepStarred && starred > 0)
            {
                lines.Add(_localizer.Plural("stacks.delete.starred", starred));
            }

            return string.Join(Environment.NewLine, lines);
        }

        bool keep;
        if (starred == 0)
        {
            if (!await _host.ConfirmAsync(_localizer["stacks.delete.title"], Text(false), _localizer["stacks.delete.confirm"], destructive: true))
            {
                return;
            }

            keep = false;
        }
        else if (await _host.ConfirmWithOptionAsync(_localizer["stacks.delete.title"], Text, _localizer["stacks.delete.keepStarred"], optionChecked: true,
                     _localizer["stacks.delete.confirm"], destructive: true) is { } answer)
        {
            keep = answer;
        }
        else
        {
            return;
        }

        var groups = Groups(keep);
        var count = groups.Sum(g => g.Count());
        if (count == 0)
        {
            _host.Notify(_localizer["stacks.delete.onlyStarred"]);
            return;
        }

        var deleted = 0;
        var watch = _actions.WatchServer([.. groups.Select(g => g.Key)]);
        foreach (var group in groups)
        {
            var result = await _actions.DeleteAsync(group.Key, [.. group.Select(m => m.Key)], permanentConfirmed: false, CancellationToken.None);
            deleted += result.Succeeded ? group.Count() : 0;
        }

        var done = deleted == count
            ? _localizer.Plural("stacks.deleted", deleted)
            : _localizer.Format("stacks.delete.partial", ("done", deleted.ToString(_localizer.Culture)), ("total", count.ToString(_localizer.Culture)));
        if (deleted > 0)
        {
            NotifyChange(done, watch);
        }
        else
        {
            _host.Notify(done);
        }

        await AfterChangeAsync();
    }

    /// <summary>
    /// Where "Move all to" can send the stack: for each account that received it, every folder of that account a
    /// message can be filed in, in the order and colors of the navigation (its Spam and Trash included; not the views made by the server, such as Starred or
    /// All mail, nor Drafts, Sent or Snoozed).
    /// </summary>
    private async Task<IReadOnlyList<StackMoveAccount>> MoveAccountsAsync(StackItemViewModel item, IReadOnlyList<AccountId> accounts, StackQuery query)
    {
        var folders = await _mail.GetAllFoldersAsync(CancellationToken.None);
        return [.. accounts.Select(id => new StackMoveAccount(
            _localizer.Format("stacks.moveTo.account", ("account", query.AccountAddresses.GetValueOrDefault(id, string.Empty))),
            [.. FolderLayout.Rows([.. folders.Where(f => f.AccountId == id)], _localizer)
                .Where(f => f.Folder.IsSelectable && f.Folder.Role is not (SpecialFolder.Flagged or SpecialFolder.All or SpecialFolder.Snoozed or SpecialFolder.Drafts or SpecialFolder.Sent))
                .Select(f => new StackMoveTarget(f, new AsyncRelayCommand(() => MoveAllAsync(item, f))))],
            _host.CanCreateFolder ? new AsyncRelayCommand(() => MoveAllToNewFolderAsync(item, id)) : null))];
    }

    /// <summary>"New folder…" of "Move all to": the folder is named and created, then the stack's messages of that account go there.</summary>
    private async Task MoveAllToNewFolderAsync(StackItemViewModel stack, AccountId accountId)
    {
        if (await _host.CreateFolderAsync(accountId) is { } created)
        {
            await MoveAllAsync(stack, new FolderItemViewModel(created, _localizer));
        }
    }

    /// <summary>Moves the messages of the stack received by the folder's account there; those already in it stay.</summary>
    internal async Task MoveAllAsync(StackItemViewModel stack, FolderItemViewModel target)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(target);
        var keys = (await TargetsAsync(stack)).Where(m => m.AccountId == target.Folder.AccountId && m.FolderId != target.Folder.Id).Select(m => m.Key).ToList();
        if (keys.Count == 0)
        {
            _host.Notify(_localizer.Format("stacks.moved.none", ("folder", target.FullName)));
            return;
        }

        var watch = _actions.WatchServer([target.Folder.AccountId]);
        var result = await _actions.MoveAsync(target.Folder.AccountId, keys, target.Folder.Id, CancellationToken.None);
        if (result.Succeeded)
        {
            NotifyChange(_localizer.Plural("stacks.moved", keys.Count, ("folder", target.FullName)), watch);
        }

        await AfterChangeAsync();
    }

    [RelayCommand]
    private async Task MarkAllUnreadAsync()
    {
        if (SelectedStack is not { } stack)
        {
            return;
        }

        var read = (await TargetsAsync(stack)).Where(m => m.Flags.HasFlag(MessageMarks.Seen)).GroupBy(m => m.AccountId).ToList();
        var watch = _actions.WatchServer([.. read.Select(g => g.Key)]);
        var marked = 0;
        foreach (var group in read)
        {
            var result = await _actions.MarkReadAsync(group.Key, [.. group.Select(m => m.Key)], false, CancellationToken.None);
            marked += result.Succeeded ? group.Count() : 0;
        }

        if (marked > 0)
        {
            NotifyChange(_localizer.Plural("stacks.markedUnread", marked), watch);
        }
        else
        {
            _host.Notify(_localizer["stacks.markedUnread.none"]);
        }

        await AfterChangeAsync();
    }

    [RelayCommand]
    private async Task StarAllAsync()
    {
        if (SelectedStack is not { } stack)
        {
            return;
        }

        var unstarred = (await TargetsAsync(stack)).Where(m => !m.Flags.HasFlag(MessageMarks.Flagged)).GroupBy(m => m.AccountId).ToList();
        var watch = _actions.WatchServer([.. unstarred.Select(g => g.Key)]);
        var starred = 0;
        foreach (var group in unstarred)
        {
            var result = await _actions.SetFlaggedAsync(group.Key, [.. group.Select(m => m.Key)], true, CancellationToken.None);
            starred += result.Succeeded ? group.Count() : 0;
        }

        if (starred > 0)
        {
            NotifyChange(_localizer.Plural("stacks.starred", starred), watch);
        }
        else
        {
            _host.Notify(_localizer["stacks.starred.none"]);
        }

        await AfterChangeAsync();
    }

    /// <summary>
    /// "Report all as spam", after a confirmation: the messages go to Spam and, as from the message list, their
    /// senders are blocked. What is already in Spam stays there.
    /// </summary>
    [RelayCommand]
    private async Task SpamAllAsync()
    {
        if (SelectedStack is not { } stack)
        {
            return;
        }

        var outside = (await TargetsAsync(stack)).Where(m => !IsInRole(m, SpecialFolder.Junk)).ToList();
        if (outside.Count == 0)
        {
            _host.Notify(_localizer["action.noTarget.Junk"]);
            return;
        }

        var senders = outside.Select(m => m.Sender).Where(a => !string.IsNullOrEmpty(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var text = _localizer.Plural("stacks.spam.message", outside.Count);
        if (senders.Count > 0 && _senders is not null)
        {
            text += Environment.NewLine + _localizer.Plural("stacks.spam.senders", senders.Count);
        }

        if (!await _host.ConfirmAsync(_localizer["stacks.spam.title"], text, _localizer["stacks.spam.confirm"], destructive: false))
        {
            return;
        }

        var groups = outside.GroupBy(m => m.AccountId).ToList();
        var watch = _actions.WatchServer([.. groups.Select(g => g.Key)]);
        var moved = 0;
        foreach (var group in groups)
        {
            var result = await _actions.MarkSpamAsync(group.Key, [.. group.Select(m => m.Key)], CancellationToken.None);
            if (result.Succeeded)
            {
                moved += group.Count();
                if (_senders is not null)
                {
                    await _senders.LearnAsync(group.Select(m => m.Sender), SenderListKind.Blocked, CancellationToken.None);
                }
            }
        }

        if (moved > 0)
        {
            NotifyChange(_localizer.Plural("stacks.spammed", moved), watch);
        }
        else
        {
            _host.Notify(_localizer["action.noTarget.Junk"]);
        }

        await AfterChangeAsync();
    }

    /// <summary>A new message to the stack's sender, from the account that received its latest message.</summary>
    [RelayCommand]
    private void WriteTo()
    {
        if (SelectedStack is { CanWrite: true } stack)
        {
            _host.WriteTo(stack.Stack.Latest.AccountId, stack.Stack.Address!);
        }
    }

    [RelayCommand]
    private Task CreateRuleAsync() => SelectedStack is { } stack ? CreateRuleAsync(stack, stack.Stack.Latest.AccountId) : Task.CompletedTask;

    /// <summary>A rule belongs to one account: the one that received the stack, or the one picked when several did.</summary>
    private Task CreateRuleAsync(StackItemViewModel stack, AccountId accountId) =>
        stack.CanWrite && _host.CanCreateStackRule ? _host.CreateStackRuleAsync(accountId, stack.Stack.Address!) : Task.CompletedTask;

    public bool CanCreateRule => _host.CanCreateStackRule;

    /// <summary>
    /// Newsletters and lists: Clean-up, where a sender can be left with the standard request. Clean-up works on one
    /// account: the one that received the stack, or, when several did, the one picked in the menu.
    /// </summary>
    [RelayCommand]
    private Task OpenCleanupAsync() => SelectedStack is { } stack ? OpenCleanupAsync(stack, stack.Stack.Latest.AccountId) : Task.CompletedTask;

    private Task OpenCleanupAsync(StackItemViewModel stack, AccountId accountId) =>
        _host.CanOpenStackCleanup ? _host.OpenStackCleanupAsync(accountId, stack.CleanupSender) : Task.CompletedTask;

    /// <summary>Every message of the stack shown, on its card (it opens on the newest ones).</summary>
    [RelayCommand]
    private Task ShowAllMessagesAsync() => ShowAllAsync(messages: true);

    [RelayCommand]
    private Task ShowAllSendersAsync() => ShowAllAsync(messages: false);

    private async Task ShowAllAsync(bool messages)
    {
        if (SelectedStack is not { IsLoadingAll: false } stack || _query is not { } query)
        {
            return;
        }

        stack.IsLoadingAll = true;
        try
        {
            var allMessages = messages || stack.ShowsAllMessages;
            var allSenders = !messages || stack.ShowsAllSenders;
            var details = await _mail.GetStackDetailsAsync(query, stack.Stack.Key,
                allMessages ? int.MaxValue : StackItemViewModel.MessagesShown,
                allSenders ? int.MaxValue : StackItemViewModel.SendersShown,
                CancellationToken.None);
            stack.Show(details, allMessages, allSenders);
        }
        finally
        {
            stack.IsLoadingAll = false;
        }
    }

    /// <summary>
    /// Says what was done, then what became of it on the server: the change is made here at once and sent in the
    /// background, so the two are told apart.
    /// </summary>
    private void NotifyChange(string message, ServerWatch watch)
    {
        _host.Notify(message + " " + _localizer["stacks.sync.sending"]);
        UiTasks.Observe(TellServerStateAsync(message, watch));
    }

    private async Task TellServerStateAsync(string message, ServerWatch watch)
    {
        var outcome = await _actions.WhenServerRepliedAsync(watch, CancellationToken.None);
        // The window's own notice of an unreachable server or of a refusal is shown first: this one, which also says what was done, stays.
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
        switch (outcome.State)
        {
            case ServerState.Refused:
                // The change was undone here from the server's state: the stacks are read again and nothing claims it was done.
                _host.Notify(_localizer.Plural("stacks.sync.refused", outcome.Refused));
                await AfterChangeAsync();
                break;
            case ServerState.Waiting:
                _host.Notify(message + " " + _localizer["stacks.sync.waiting"]);
                break;
            default:
                _host.Notify(message + " " + _localizer["stacks.sync.done"]);
                break;
        }
    }

    public bool CanOpenCleanup => _host.CanOpenStackCleanup;

    [RelayCommand]
    private Task OpenMessageAsync(StackMessageItem? item) =>
        item is null ? Task.CompletedTask : _host.OpenStackMessageAsync(item.Row.AccountId, item.Row.Message.FolderId, item.Row.Message.Key);

    /// <summary>From a stack of senders (a kind, an address, a domain): the stacks by sender, on that sender.</summary>
    [RelayCommand]
    private void ShowSender(StackSenderItem? sender)
    {
        if (sender is null)
        {
            return;
        }

        // The stacks by sender are read again: that sender's is opened once they are there.
        _wantedKey = $"{StackGrouping.Sender}:{sender.Sender.Address}";
        if (SelectedGrouping?.Value == StackGrouping.Sender)
        {
            Show();
        }
        else
        {
            SelectedGrouping = GroupingOptions.First(o => o.Value == StackGrouping.Sender);
        }
    }

    /// <summary>Every message of a stack, read when an action is asked on all of them.</summary>
    private async Task<IReadOnlyList<StackTarget>> TargetsAsync(StackItemViewModel stack) =>
        _query is { } query ? await _mail.GetStackTargetsAsync(query, stack.Stack.Key, CancellationToken.None) : [];

    private bool IsInRole(StackTarget target, SpecialFolder role) => _folders.FirstOrDefault(f => f.Id == target.FolderId)?.Role == role;

    private async Task AfterChangeAsync()
    {
        await _host.RefreshAfterStackChangeAsync();
        await LoadAsync();
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (HasLoaded)
        {
            Show();
        }
    }

    private static IconKind GroupingIcon(StackGrouping grouping) => grouping switch
    {
        StackGrouping.Organization => IconKind.Company,
        StackGrouping.Kind => IconKind.Kinds,
        StackGrouping.Address => IconKind.AtSign,
        StackGrouping.MailingList => IconKind.List,
        StackGrouping.Account => IconKind.Account,
        StackGrouping.Attachments => IconKind.Attachment,
        _ => IconKind.User,
    };

    public void Dispose()
    {
        _localizer.PropertyChanged -= OnLanguageChanged;
        if (Interlocked.Exchange(ref _loading, null) is { } loading)
        {
            loading.Cancel();
            loading.Dispose();
        }
        foreach (var option in GroupingOptions.Cast<LocalizedOption>().Concat(OrderOptions).Concat(ScopeOptions).Concat(PeriodOptions))
        {
            option.Dispose();
        }
    }
}

/// <summary>One row of the Stacks list, and the card shown when it is selected.</summary>
public sealed class StackItemViewModel : ObservableObject
{
    /// <summary>The most messages and senders a card lists.</summary>
    public const int MessagesShown = 200;
    public const int SendersShown = 50;

    private readonly Localizer _localizer;
    private readonly ContactNames? _contacts;
    private readonly DateTimeOffset _now;
    private int _senderCount;

    public StackItemViewModel(MessageStack stack, Localizer localizer, DateTimeOffset now, IReadOnlyDictionary<AccountId, string> accountNames, StackOrder order = StackOrder.Latest, ContactNames? contacts = null)
    {
        Stack = stack;
        _localizer = localizer;
        _contacts = contacts;
        _now = now;
        var latest = stack.Latest.Message;
        Title = stack.Grouping switch
        {
            StackGrouping.Kind => localizer[$"stacks.kind.{stack.Kind}"],
            StackGrouping.Address when stack.Address is null => localizer["stacks.address.other"],
            StackGrouping.Address => stack.Address,
            StackGrouping.Account => stack.AccountId is { } id && accountNames.TryGetValue(id, out var name) ? name : stack.Address ?? string.Empty,
            StackGrouping.Sender or StackGrouping.Attachments when contacts?.NameOf(stack.Address) is { } saved => saved,
            _ => stack.Name ?? stack.Address ?? stack.Key,
        };
        IsSender = stack.Grouping is StackGrouping.Sender or StackGrouping.Attachments;
        Initial = DisplayFormat.Initial(Title, localizer.Culture);
        AvatarBrushKey = DisplayFormat.AvatarBrushKey(stack.Address ?? stack.Key);
        Icon = stack.Grouping switch
        {
            StackGrouping.Kind => stack.Kind switch
            {
                MailKind.Person => IconKind.User,
                MailKind.Newsletter => IconKind.Newsletter,
                MailKind.Notification => IconKind.Bell,
                MailKind.MailingList => IconKind.List,
                _ => IconKind.Spinner,
            },
            StackGrouping.Address => IconKind.AtSign,
            StackGrouping.MailingList => IconKind.List,
            StackGrouping.Organization => IconKind.Company,
            StackGrouping.Account => IconKind.Account,
            _ => IconKind.User,
        };
        CountText = stack.Unread > 0
            ? localizer.Plural("stacks.count.unread", stack.Unread, ("total", stack.Count.ToString("N0", localizer.Culture)))
            : stack.Count.ToString("N0", localizer.Culture);
        // Ordered by size, the row says the room the stack takes, which is what it is ranked on.
        TimeText = order == StackOrder.Size ? DisplayFormat.FileSize(stack.Size, localizer) : DisplayFormat.ListTime(latest.Date, now, localizer);
        Subject = latest.Subject;
        Preview = IsSender || stack.Grouping == StackGrouping.MailingList
            ? latest.Preview
            : localizer.Format("stacks.latestFrom", ("sender", latest.From is { } from ? contacts.LabelOf(from) : string.Empty), ("subject", latest.Subject));
        Exposure = stack.Exposure;
        AccessibleName = localizer.Format("stacks.row.accessible", ("stack", Title), ("count", CountText), ("time", TimeText), ("subject", Subject));
    }

    public MessageStack Stack { get; }

    public string Title { get; }

    /// <summary>The stack is one sender: a round avatar, and "write to" on its card.</summary>
    public bool IsSender { get; }

    public bool IsGroup => !IsSender;

    public string Initial { get; }

    public string AvatarBrushKey { get; }

    public IconKind Icon { get; }

    public bool IsPinned => Stack.IsPinned;

    public bool HasUnread => Stack.Unread > 0;

    public string CountText { get; }

    public string TimeText { get; }

    public string Subject { get; }

    public string Preview { get; }

    public string AccessibleName { get; }

    public bool CanWrite => IsSender && Stack.Address is not null;

    /// <summary>Newsletters or list mail: Clean-up can leave them.</summary>
    public bool IsBulk => Stack.Grouping == StackGrouping.MailingList
        || (Stack.Grouping == StackGrouping.Kind ? Stack.Kind is MailKind.Newsletter or MailKind.MailingList : Stack.HasBulkMail);

    /// <summary>Under the name on the card: the address, the domain, or what the stack gathers.</summary>
    public string Detail => Stack.Grouping switch
    {
        StackGrouping.Sender or StackGrouping.Attachments or StackGrouping.Organization or StackGrouping.MailingList or StackGrouping.Account => Stack.Address ?? string.Empty,
        _ => HasDetails ? _localizer.Plural("stacks.senders", _senderCount) : string.Empty,
    };

    public string MessagesStat => Stack.Count.ToString("N0", _localizer.Culture);

    public string UnreadStat => Stack.Unread.ToString("N0", _localizer.Culture);

    public string AnsweredStat => Stack.Answered.ToString("N0", _localizer.Culture);

    public string FirstStat => DisplayFormat.ListTime(Stack.First, _now, _localizer);

    public string SizeStat => DisplayFormat.FileSize(Stack.Size, _localizer);

    /// <summary>Height of the tallest bar of the 12-week chart.</summary>
    public const double WeekBarHeight = 34;

    /// <summary>Messages per week over the last 12 weeks, as bar heights (a thin line for an empty week).</summary>
    public IReadOnlyList<double> Weeks
    {
        get
        {
            var weeks = Stack.Weekly;
            var max = Math.Max(1, weeks.Max());
            return [.. weeks.Select(w => Math.Max(2, WeekBarHeight * w / max))];
        }
    }

    public string WeeksText => _localizer.Plural("stacks.weeks", Stack.Weekly.Sum());

    public AddressExposure? Exposure { get; }

    public bool HasExposure => Exposure is not null;

    public string ExposureText => Exposure is { } exposure
        ? _localizer.Format("stacks.exposure", ("sender", exposure.FirstSender.DisplayName), ("count", exposure.LaterSenders.ToString(_localizer.Culture)))
        : string.Empty;

    /// <summary>The stack gathers several senders: its card lists them (a kind, an address, a domain, a list, an account).</summary>
    public bool ShowsSenders => !IsSender;

    /// <summary>The messages and senders of the card were read (they are when the stack is opened).</summary>
    public bool HasDetails { get; private set; }

    public IReadOnlyList<StackSenderItem> Senders { get; private set; } = [];

    public IReadOnlyList<StackMessageItem> Messages { get; private set; } = [];

    /// <summary>The accounts that received the stack, each with the commands that create a rule and open Clean-up for it.</summary>
    public IReadOnlyList<StackAccountItem> Accounts { get; set; } = [];

    /// <summary>"Move all to": the folders of each account that received the stack.</summary>
    public IReadOnlyList<StackMoveAccount> MoveAccounts { get; set; } = [];

    /// <summary>
    /// The "Move all to" menu: the folders of the account when one received the whole stack; otherwise one entry per
    /// account, with its folders under it (only that account's messages move).
    /// </summary>
    public IReadOnlyList<StackMoveNode> MoveMenu => MoveAccounts.Count == 1
        ? MoveAccounts[0].Nodes(_localizer)
        : [.. MoveAccounts.Select(a => new StackMoveNode(a.Header, IconKind.Account, null, null, a.Nodes(_localizer)))];

    /// <summary>Several accounts received this sender: a rule is created for the one picked.</summary>
    public bool AsksRuleAccount => CanWrite && Accounts.Count > 1;

    public bool CreatesRuleDirectly => CanWrite && Accounts.Count <= 1;

    /// <summary>A newsletter received by several accounts: Clean-up opens on the account picked, never on a guess.</summary>
    public bool AsksCleanupAccount => IsBulk && Accounts.Count > 1;

    public bool OpensCleanupDirectly => IsBulk && Accounts.Count <= 1;

    /// <summary>The card lists every message of the stack, not only the newest ones.</summary>
    public bool ShowsAllMessages { get; private set; }

    public bool ShowsAllSenders { get; private set; }

    /// <summary>The whole stack is being read for the card.</summary>
    public bool IsLoadingAll
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool HasMoreMessages => HasDetails && Stack.Count > Messages.Count;

    public string MoreMessagesText => _localizer.Plural("stacks.moreMessages", Math.Max(0, Stack.Count - Messages.Count));

    public bool HasMoreSenders => HasDetails && _senderCount > Senders.Count;

    public string MoreSendersText => _localizer.Plural("stacks.moreSenders", Math.Max(0, _senderCount - Senders.Count));

    /// <summary>The sender Clean-up opens on: the stack's own, or the one of a list's latest message.</summary>
    public string? CleanupSender => Stack.Grouping switch
    {
        StackGrouping.Sender or StackGrouping.Attachments => Stack.Address,
        StackGrouping.MailingList => MessageStacks.SenderOf(Stack.Latest.Message.From?.Address),
        _ => null,
    };

    /// <summary>Fills the card with what was read for it: the newest ones, or all of them.</summary>
    public void Show(StackDetails details, bool allMessages = false, bool allSenders = false)
    {
        ArgumentNullException.ThrowIfNull(details);
        Messages = [.. details.Messages.Select(m => new StackMessageItem(m, _localizer, _now, _contacts))];
        Senders = [.. details.Senders.Select(s => new StackSenderItem(s, _localizer, _now, _contacts))];
        _senderCount = details.SenderCount;
        ShowsAllMessages = allMessages;
        ShowsAllSenders = allSenders;
        HasDetails = true;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>A folder "Move all to" can send a stack to.</summary>
public sealed record StackMoveTarget(FolderItemViewModel Folder, System.Windows.Input.ICommand Move);

/// <summary>An entry of the "Move all to" menu: a folder (with its command), or an account holding folders.</summary>
public sealed record StackMoveNode(string Header, IconKind Icon, string? IconBrushKey, System.Windows.Input.ICommand? Move, IReadOnlyList<StackMoveNode> Children)
{
    public static StackMoveNode Of(StackMoveTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new StackMoveNode(target.Folder.FullName, target.Folder.Icon, target.Folder.IconBrushKey, target.Move, []);
    }
}

/// <summary>An account that received a stack, with the folders its messages can be moved to.</summary>
public sealed record StackMoveAccount(string Header, IReadOnlyList<StackMoveTarget> Targets, System.Windows.Input.ICommand? NewFolder = null)
{
    /// <summary>Its folders, then "New folder…" when folders can be created.</summary>
    public IReadOnlyList<StackMoveNode> Nodes(Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        IEnumerable<StackMoveNode> nodes = Targets.Select(StackMoveNode.Of);
        return [.. NewFolder is { } create ? nodes.Append(new StackMoveNode(localizer["folder.menu.newFolder"], IconKind.Add, null, create, [])) : nodes];
    }
}

/// <summary>An account that received a stack, in the choice of where a rule goes.</summary>
public sealed record StackAccountItem(AccountId Id, string Address, System.Windows.Input.ICommand CreateRule, System.Windows.Input.ICommand OpenCleanup);

/// <summary>A message on a stack's card.</summary>
public sealed class StackMessageItem(StackRow row, Localizer localizer, DateTimeOffset now, ContactNames? contacts = null)
{
    public StackRow Row { get; } = row;

    public string Subject { get; } = string.IsNullOrWhiteSpace(row.Message.Subject) ? localizer["message.subject.empty"] : row.Message.Subject;

    public string Preview { get; } = row.Message.Preview;

    public string Sender { get; } = row.Message.From is { } from ? contacts.LabelOf(from) : string.Empty;

    public string TimeText { get; } = DisplayFormat.ListTime(row.Message.Date, now, localizer);

    public bool IsUnread => Row.Message.IsUnread;

    public bool HasAttachments => Row.Message.HasAttachments;
}

/// <summary>A sender on the card of a stack that gathers several.</summary>
public sealed class StackSenderItem(StackSender sender, Localizer localizer, DateTimeOffset now, ContactNames? contacts = null)
{
    public StackSender Sender { get; } = sender;

    public string Name { get; } = contacts?.NameOf(sender.Address) ?? sender.DisplayName;

    public string Address => Sender.Address;

    public string Initial { get; } = DisplayFormat.Initial(contacts?.NameOf(sender.Address) ?? sender.DisplayName, localizer.Culture);

    public string AvatarBrushKey { get; } = DisplayFormat.AvatarBrushKey(sender.Address);

    public string CountText { get; } = sender.Count.ToString(localizer.Culture);

    public string FirstText { get; } = localizer.Format("stacks.firstSeen", ("date", DisplayFormat.ListTime(sender.First, now, localizer)));
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

    /// <summary>The Rules page, a new rule for this sender.</summary>
    Task CreateStackRuleAsync(string sender);

    /// <summary>The Clean-up window (senders, subscriptions, old and large mail).</summary>
    bool CanOpenStackCleanup { get; }

    Task OpenStackCleanupAsync();

    /// <summary>Opens a new message to this address, from this account.</summary>
    void WriteTo(AccountId accountId, string address);

    Task OpenSettingsAsync(SettingsSection? section);

    Task<bool> ConfirmAsync(string title, string message, string confirm, bool destructive);

    void Notify(string message);

    /// <summary>The mail changed here (read, archived, deleted): the mail view and its counters follow.</summary>
    Task RefreshAfterStackChangeAsync();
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
    private IReadOnlyList<StackRow> _rows = [];
    private IReadOnlyList<MailFolder> _folders = [];
    private CancellationTokenSource? _loading;
    private bool _applying;

    public StacksViewModel(IStacksHost host, MailQueries mail, MessageActions actions, SynchronizeAccount sync, PreferencesSession preferences,
        IPreferencesStore? store, Localizer localizer, TimeProvider time)
    {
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
        SelectedOrder = OrderOptions.First(o => o.Value == current.StacksOrder);
        SelectedScope = ScopeOptions.First(o => o.Value == current.StacksScope);
        SelectedPeriod = PeriodOptions[0];
        _applying = false;
        _localizer.PropertyChanged += OnLanguageChanged;
    }

    public IReadOnlyList<OptionItem<StackGrouping>> GroupingOptions { get; }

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
            var scope = SelectedScope?.Value ?? StackScope.Inboxes;
            var accounts = _host.StackAccounts.Select(a => a.Id).ToHashSet();
            var folders = (await _mail.GetAllFoldersAsync(token)).Where(f => accounts.Contains(f.AccountId) && f.IsSelectable && InScope(f, scope)).ToList();
            var rows = await _mail.GetStackRowsAsync([.. folders.Select(f => f.Id)], token);
            token.ThrowIfCancellationRequested();
            _folders = folders;
            _rows = rows;
            Regroup();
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

    /// <summary>Groups what was read again, keeping the stack shown when it is still there.</summary>
    private void Regroup()
    {
        var now = _time.GetUtcNow();
        var since = (SelectedPeriod?.Value ?? StackPeriod.Any) switch
        {
            StackPeriod.Week => now.AddDays(-7),
            StackPeriod.Month => now.AddMonths(-1),
            StackPeriod.Year => now.AddYears(-1),
            _ => DateTimeOffset.MinValue,
        };
        var rows = _rows.Where(r => r.Message.Date >= since && (!UnreadOnly || r.Message.IsUnread));
        var grouping = SelectedGrouping?.Value ?? StackGrouping.Sender;
        var addresses = _host.StackAccounts.ToDictionary(a => a.Id, a => a.EmailAddress);
        var pinned = _preferences.Current.PinnedStacks.ToHashSet(StringComparer.Ordinal);
        var stacks = MessageStacks.Build(rows, grouping, SelectedOrder?.Value ?? StackOrder.Latest, pinned, addresses);
        var names = _host.StackAccounts.ToDictionary(a => a.Id, a => a.DisplayName);
        var selectedKey = SelectedStack?.Stack.PinKey;
        Stacks.Clear();
        foreach (var stack in stacks)
        {
            Stacks.Add(new StackItemViewModel(stack, _localizer, now, names));
        }

        SelectedStack = Stacks.FirstOrDefault(s => s.Stack.PinKey == selectedKey);
        Summary = _localizer.Plural($"stacks.summary.{grouping}", stacks.Count);
        var cached = _rows.Count;
        var onServer = _folders.Sum(f => (long)f.TotalCount);
        HasMoreOnServer = onServer > cached;
        CoverageText = HasMoreOnServer
            ? _localizer.Format("stacks.coverage.partial", ("cached", cached.ToString("N0", _localizer.Culture)), ("total", onServer.ToString("N0", _localizer.Culture)))
            : _localizer.Plural("stacks.coverage.all", cached);
        var unsorted = grouping is StackGrouping.Kind or StackGrouping.MailingList ? _rows.Count(r => r.Kind == MailKind.Unknown) : 0;
        UnsortedText = unsorted > 0 ? _localizer.Plural("stacks.unsorted", unsorted) : string.Empty;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(GroupingChipText));
    }

    partial void OnSelectedGroupingChanged(OptionItem<StackGrouping>? value) => OnFilterChanged(p => p with { StacksGrouping = value?.Value ?? StackGrouping.Sender });

    partial void OnSelectedOrderChanged(OptionItem<StackOrder>? value) => OnFilterChanged(p => p with { StacksOrder = value?.Value ?? StackOrder.Latest });

    partial void OnSelectedPeriodChanged(OptionItem<StackPeriod>? value) => OnFilterChanged(null);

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
            Regroup();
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
        Regroup();
    }

    [RelayCommand]
    private async Task MarkAllReadAsync()
    {
        if (SelectedStack is not { } stack)
        {
            return;
        }

        foreach (var group in stack.Stack.Messages.Where(m => m.Message.IsUnread).GroupBy(m => m.AccountId))
        {
            await _actions.MarkReadAsync(group.Key, [.. group.Select(m => m.Message.Key)], true, CancellationToken.None);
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
        foreach (var group in stack.Stack.Messages.Where(m => !IsInRole(m, SpecialFolder.Archive)).GroupBy(m => m.AccountId))
        {
            var result = await _actions.ArchiveAsync(group.Key, [.. group.Select(m => m.Message.Key)], CancellationToken.None);
            archived += result.Succeeded ? group.Count() : 0;
        }

        _host.Notify(archived > 0 ? _localizer.Plural("stacks.archived", archived) : _localizer["action.noTarget.Archive"]);
        await AfterChangeAsync();
    }

    [RelayCommand]
    private async Task DeleteAllAsync()
    {
        if (SelectedStack is not { } stack)
        {
            return;
        }

        var count = stack.Stack.Count;
        if (!await _host.ConfirmAsync(
                _localizer["stacks.delete.title"],
                _localizer.Plural("stacks.delete.message", count),
                _localizer["stacks.delete.confirm"],
                destructive: true))
        {
            return;
        }

        foreach (var group in stack.Stack.Messages.GroupBy(m => m.AccountId))
        {
            await _actions.DeleteAsync(group.Key, [.. group.Select(m => m.Message.Key)], permanentConfirmed: false, CancellationToken.None);
        }

        _host.Notify(_localizer.Plural("stacks.deleted", count));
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
    private Task CreateRuleAsync() =>
        SelectedStack is { CanWrite: true } stack && _host.CanCreateStackRule ? _host.CreateStackRuleAsync(stack.Stack.Address!) : Task.CompletedTask;

    public bool CanCreateRule => _host.CanCreateStackRule;

    /// <summary>Newsletters and lists: Clean-up, where a sender can be left with the standard request.</summary>
    [RelayCommand]
    private Task OpenCleanupAsync() => _host.CanOpenStackCleanup ? _host.OpenStackCleanupAsync() : Task.CompletedTask;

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

        SelectedGrouping = GroupingOptions.First(o => o.Value == StackGrouping.Sender);
        SelectedStack = Stacks.FirstOrDefault(s => s.Stack.Key == sender.Sender.Address);
    }

    private bool IsInRole(StackRow row, SpecialFolder role) => _folders.FirstOrDefault(f => f.Id == row.Message.FolderId)?.Role == role;

    private async Task AfterChangeAsync()
    {
        await _host.RefreshAfterStackChangeAsync();
        await LoadAsync();
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (HasLoaded)
        {
            Regroup();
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
public sealed class StackItemViewModel
{
    private readonly Localizer _localizer;
    private readonly DateTimeOffset _now;
    private IReadOnlyList<StackMessageItem>? _messages;
    private IReadOnlyList<StackSenderItem>? _senders;

    public StackItemViewModel(MessageStack stack, Localizer localizer, DateTimeOffset now, IReadOnlyDictionary<AccountId, string> accountNames)
    {
        Stack = stack;
        _localizer = localizer;
        _now = now;
        var latest = stack.Latest.Message;
        Title = stack.Grouping switch
        {
            StackGrouping.Kind => localizer[$"stacks.kind.{stack.Kind}"],
            StackGrouping.Address when stack.Address is null => localizer["stacks.address.other"],
            StackGrouping.Address => stack.Address,
            StackGrouping.Account => stack.AccountId is { } id && accountNames.TryGetValue(id, out var name) ? name : stack.Address ?? string.Empty,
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
            ? localizer.Plural("stacks.count.unread", stack.Unread, ("total", stack.Count.ToString(localizer.Culture)))
            : stack.Count.ToString(localizer.Culture);
        TimeText = DisplayFormat.ListTime(latest.Date, now, localizer);
        Subject = latest.Subject;
        Preview = IsSender || stack.Grouping == StackGrouping.MailingList
            ? latest.Preview
            : localizer.Format("stacks.latestFrom", ("sender", latest.From?.Label ?? string.Empty), ("subject", latest.Subject));
        Exposure = MessageStacks.Exposure(stack);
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
        || (Stack.Grouping == StackGrouping.Kind ? Stack.Kind is MailKind.Newsletter or MailKind.MailingList : Stack.Messages.Any(m => m.Kind is MailKind.Newsletter or MailKind.MailingList));

    /// <summary>Under the name on the card: the address, the domain, or what the stack gathers.</summary>
    public string Detail => Stack.Grouping switch
    {
        StackGrouping.Sender or StackGrouping.Attachments or StackGrouping.Organization or StackGrouping.MailingList or StackGrouping.Account => Stack.Address ?? string.Empty,
        _ => _localizer.Plural("stacks.senders", Stack.Senders().Count),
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
            var weeks = Stack.Weekly(_now);
            var max = Math.Max(1, weeks.Max());
            return [.. weeks.Select(w => Math.Max(2, WeekBarHeight * w / max))];
        }
    }

    public string WeeksText => _localizer.Plural("stacks.weeks", Stack.Weekly(_now).Sum());

    public AddressExposure? Exposure { get; }

    public bool HasExposure => Exposure is not null;

    public string ExposureText => Exposure is { } exposure
        ? _localizer.Format("stacks.exposure", ("sender", exposure.FirstSender.DisplayName), ("count", exposure.LaterSenders.ToString(_localizer.Culture)))
        : string.Empty;

    /// <summary>The stack gathers several senders: its card lists them (a kind, an address, a domain, a list, an account).</summary>
    public bool ShowsSenders => !IsSender;

    public IReadOnlyList<StackSenderItem> Senders => _senders ??= [.. Stack.Senders().Take(50).Select(s => new StackSenderItem(s, _localizer, _now))];

    public IReadOnlyList<StackMessageItem> Messages => _messages ??= [.. Stack.Messages.Take(200).Select(m => new StackMessageItem(m, _localizer, _now))];

    public bool HasMoreMessages => Stack.Count > 200;

    public string MoreMessagesText => _localizer.Plural("stacks.moreMessages", Stack.Count - 200);
}

/// <summary>A message on a stack's card.</summary>
public sealed class StackMessageItem(StackRow row, Localizer localizer, DateTimeOffset now)
{
    public StackRow Row { get; } = row;

    public string Subject { get; } = string.IsNullOrWhiteSpace(row.Message.Subject) ? localizer["message.subject.empty"] : row.Message.Subject;

    public string Preview { get; } = row.Message.Preview;

    public string Sender { get; } = row.Message.From?.Label ?? string.Empty;

    public string TimeText { get; } = DisplayFormat.ListTime(row.Message.Date, now, localizer);

    public bool IsUnread => Row.Message.IsUnread;

    public bool HasAttachments => Row.Message.HasAttachments;
}

/// <summary>A sender on the card of a stack that gathers several.</summary>
public sealed class StackSenderItem(StackSender sender, Localizer localizer, DateTimeOffset now)
{
    public StackSender Sender { get; } = sender;

    public string Name => Sender.DisplayName;

    public string Address => Sender.Address;

    public string Initial { get; } = DisplayFormat.Initial(sender.DisplayName, localizer.Culture);

    public string AvatarBrushKey { get; } = DisplayFormat.AvatarBrushKey(sender.Address);

    public string CountText { get; } = sender.Count.ToString(localizer.Culture);

    public string FirstText { get; } = localizer.Format("stacks.firstSeen", ("date", DisplayFormat.ListTime(sender.First, now, localizer)));
}

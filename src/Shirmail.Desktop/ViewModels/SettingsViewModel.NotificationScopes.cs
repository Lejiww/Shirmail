// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Whose notifications the settings show: all accounts, or one of them.</summary>
public sealed partial class NotificationScope : ObservableObject
{
    private readonly Localizer _localizer;

    public NotificationScope(AccountSettingsItemViewModel? item, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        _localizer = localizer;
        Item = item;
        Account = item?.Account;
    }

    /// <summary>The account as the lists show it (its colour and picture); null for all accounts.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(AccessibleName))]
    public partial AccountSettingsItemViewModel? Item { get; private set; }

    /// <summary>The account with its notification settings in force; null for all accounts.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(IsApart), nameof(StateText), nameof(AccessibleName))]
    public partial Account? Account { get; internal set; }

    public AccountId? Id => Account?.Id;

    public bool IsAll => Account is null;

    /// <summary>The account does not follow the settings of all accounts: it has its own, or its new mail is silent.</summary>
    public bool IsApart => Account is { SharesNotificationSettings: false };

    /// <summary>The account as its notifications name it: the name chosen for it, else its address.</summary>
    public string Label => Account?.NameOrAddress ?? _localizer["settings.notifications.scope.all"];

    /// <summary>What the account does with the settings of all accounts, in a few words.</summary>
    public string StateText => _localizer[Account switch
    {
        null => "settings.notifications.scope.all.text",
        { SharesNotificationSettings: true } => "settings.notifications.scope.shared",
        { NotifyNewMail: false } => "settings.notifications.scope.silent",
        _ => "settings.notifications.scope.own",
    }];

    public string AccessibleName => DisplayText.List(_localizer, Label, StateText);

    /// <summary>What a screen reader says of the choice in force.</summary>
    public override string ToString() => Label;

    internal void Show(AccountSettingsItemViewModel item)
    {
        Item = item;
        Account = item.Account;
    }

    /// <summary>The language changed: the texts are read again.</summary>
    internal void Refresh()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(AccessibleName));
    }
}

/// <summary>
/// The Notifications section, for all accounts or for one. The same choices show either way: those of all accounts
/// are preferences; an account follows them until it is given its own, which start as a copy and are then kept with
/// the account.
/// </summary>
public sealed partial class SettingsViewModel
{
    private ManageAccounts? _manageAccounts;
    private IDesktopNotifier? _notifier;
    private bool _refreshingScopes;

    /// <summary>Lets the settings give each account its own notifications, and lead to the system's page about them.</summary>
    public void UseNotificationAccounts(ManageAccounts manage, IDesktopNotifier notifier)
    {
        ArgumentNullException.ThrowIfNull(manage);
        ArgumentNullException.ThrowIfNull(notifier);
        _manageAccounts = manage;
        _notifier = notifier;
        RefreshNotificationScopes();
        OnPropertyChanged(nameof(ShowsSystemNotificationSettings));
    }

    /// <summary>All accounts first, then each account.</summary>
    public ObservableCollection<NotificationScope> NotificationScopes { get; } = [];

    /// <summary>The choice is offered with several accounts (a single one simply follows "all accounts", unless it already has its own settings).</summary>
    public bool HasNotificationScopes => NotificationScopes.Count > 2 || NotificationScopes.Any(s => s.IsApart);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotificationAccount), nameof(ShowsMobileDataChoice), nameof(ShowsNotificationChoices), nameof(ShowsNotificationStyle), nameof(ShowsNotificationDisplay), nameof(ShowsAccountsApart),
        nameof(ShowsSystemNotificationSettings), nameof(SystemNotificationText))]
    public partial NotificationScope? SelectedNotificationScope { get; set; }

    /// <summary>The settings shown are those of one account.</summary>
    public bool IsNotificationAccount => SelectedNotificationScope is { IsAll: false };

    /// <summary>The account shown follows the settings of all accounts.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNotificationChoices), nameof(ShowsNotificationDisplay), nameof(ShowsSystemNotificationSettings), nameof(SystemNotificationText))]
    public partial bool SharesNotifications { get; set; } = true;

    /// <summary>The choices are hidden while the account shown follows those of all accounts.</summary>
    public bool ShowsNotificationChoices => !IsNotificationAccount || !SharesNotifications;

    /// <summary>Shirmail's notifications or the system's: one choice for this computer, not one per account.</summary>
    public bool ShowsNotificationStyle => HasWindows && !IsNotificationAccount;

    /// <summary>That choice, or, for an account with its own settings, only why the system's notifications ignore the durations.</summary>
    public bool ShowsNotificationDisplay => ShowsNotificationStyle || (HasWindows && !UsesOwnNotifications && ShowsNotificationChoices);

    /// <summary>Changes to the settings of all accounts leave some accounts out: they are named, with the way to bring them back.</summary>
    public bool ShowsAccountsApart => !IsNotificationAccount && NotificationScopes.Any(s => s.IsApart);

    public string AccountsApartText => _localizer.Format(
        "settings.notifications.apart",
        ("accounts", DisplayText.List(_localizer, NotificationScopes.Where(s => s.IsApart).Select(s => s.Label))));

    /// <summary>Completes when the last change made to an account is saved.</summary>
    public Task PendingNotificationSave { get; private set; } = Task.CompletedTask;

    /// <summary>Shows the notification settings of <paramref name="account"/> (asked for from its own settings).</summary>
    public void ShowNotifications(AccountId account)
    {
        Show(SettingsSection.Notifications);
        if (NotificationScopes.FirstOrDefault(s => s.Id == account) is { } scope)
        {
            SelectedNotificationScope = scope;
        }
    }

    partial void OnSelectedNotificationScopeChanged(NotificationScope? oldValue, NotificationScope? newValue)
    {
        // The list gives nothing for a moment while its rows change: the choice made stays.
        if (newValue is null)
        {
            if (oldValue is not null && !_refreshingScopes)
            {
                SelectedNotificationScope = NotificationScopes.Contains(oldValue) ? oldValue : NotificationScopes.FirstOrDefault();
            }

            return;
        }

        SystemNotificationStatus = string.Empty;
        ShowNotificationChoices();
    }

    /// <summary>Follows the settings of all accounts again, or takes a copy of them to change for this account only.</summary>
    partial void OnSharesNotificationsChanged(bool value)
    {
        if (_loading || SelectedNotificationScope is not { Account: { } account } scope)
        {
            return;
        }

        var preferences = Preferences.ForAccount(account);
        SaveNotifications(scope, value || preferences.NotificationsEnabled, value ? null : preferences.ToAccountNotifications());
        ShowNotificationChoices();
    }

    /// <summary>Every account follows the settings of all accounts again.</summary>
    [RelayCommand]
    private void ShareNotificationsWithEveryAccount()
    {
        foreach (var scope in NotificationScopes.Where(s => s.IsApart).ToList())
        {
            SaveNotifications(scope, true, null);
        }
    }

    /// <summary>A choice of the Notifications section changed: it goes to the account shown, or to the preferences.</summary>
    private void UpdateNotifications(Func<UserPreferences, UserPreferences> change)
    {
        if (_loading)
        {
            return;
        }

        if (SelectedNotificationScope is not { Account: { } account } scope)
        {
            Update(change);
            return;
        }

        var changed = change(Preferences.ForAccount(account)).Normalize();
        SaveNotifications(scope, changed.NotificationsEnabled, changed.ToAccountNotifications());
    }

    /// <summary>Puts the choices of the scope shown in the controls, without saving anything.</summary>
    private void ShowNotificationChoices()
    {
        var account = SelectedNotificationScope?.Account;
        var preferences = Preferences.ForAccount(account);
        var loading = _loading;
        _loading = true;
        SharesNotifications = account is null or { SharesNotificationSettings: true };
        NotificationsEnabled = preferences.NotificationsEnabled;
        SelectedNotificationDetail = NotificationDetailOptions.First(o => o.Value == preferences.NewMailDetail);
        SelectedNewMailDuration = NewMailDurationOptions.First(o => o.Value == preferences.NewMailNotificationSeconds);
        ReminderNotificationsEnabled = preferences.ReminderNotificationsEnabled;
        SelectedReminderDetail = ReminderDetailOptions.First(o => o.Value == preferences.ReminderDetail);
        SelectedReminderDuration = ReminderDurationOptions.First(o => o.Value == preferences.ReminderNotificationSeconds);
        RuleNotificationsEnabled = preferences.RuleNotificationsEnabled;
        SelectedRuleDuration = RuleDurationOptions.First(o => o.Value == preferences.RuleNotificationSeconds);
        _loading = loading;
    }

    /// <summary>The settings of an account apply at once, and are saved one change after the other.</summary>
    private void SaveNotifications(NotificationScope scope, bool notifyNewMail, AccountNotifications? notifications)
    {
        if (_manageAccounts is not { } manage || scope.Account is not { } account)
        {
            return;
        }

        scope.Account = account with { NotifyNewMail = notifyNewMail, Notifications = notifications };
        RefreshAccountsApart();
        PendingNotificationSave = SaveNotificationsAsync(PendingNotificationSave, manage, account.Id, notifyNewMail, notifications);
        UiTasks.Observe(PendingNotificationSave);
    }

    private async Task SaveNotificationsAsync(Task previous, ManageAccounts manage, AccountId account, bool notifyNewMail, AccountNotifications? notifications)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        await manage.SetNotificationsAsync(account, notifyNewMail, notifications, CancellationToken.None);
        KeepNotificationSources();
    }

    private void KeepNotificationSources() =>
        _notifier?.KeepSources([.. NotificationScopes.Select(s => s.Account).OfType<Account>().Where(a => a.Notifications is not null).Select(a => a.Id)]);

    /// <summary>The accounts changed (one added, removed, renamed, set in its own dialog): the list follows and the one shown stays.</summary>
    private void RefreshNotificationScopes()
    {
        if (_manageAccounts is null)
        {
            return;
        }

        var selected = SelectedNotificationScope;
        _refreshingScopes = true;
        ListMerge.Apply(
            NotificationScopes,
            [null, .. AccountsSection?.Items ?? []],
            s => s.Id?.Value ?? Guid.Empty,
            i => i?.Account.Id.Value ?? Guid.Empty,
            i => new NotificationScope(i, _localizer),
            (scope, item) =>
            {
                if (item is not null)
                {
                    scope.Show(item);
                }

                return true;
            });
        _refreshingScopes = false;
        SelectedNotificationScope = selected is not null && NotificationScopes.Contains(selected) ? selected : NotificationScopes[0];
        ShowNotificationChoices();
        RefreshAccountsApart();
    }

    private void RefreshAccountsApart()
    {
        OnPropertyChanged(nameof(HasNotificationScopes));
        OnPropertyChanged(nameof(ShowsAccountsApart));
        OnPropertyChanged(nameof(AccountsApartText));
    }

    private void RefreshNotificationScopeTexts()
    {
        foreach (var scope in NotificationScopes)
        {
            scope.Refresh();
        }

        OnPropertyChanged(nameof(AccountsApartText));
        OnPropertyChanged(nameof(SystemNotificationText));
        SystemNotificationStatus = string.Empty;
    }

    // ---- What the system sets ----------------------------------------------------------------

    /// <summary>
    /// The system's own page is offered where its settings apply: always on a phone (a page per account with its own
    /// settings), and on a computer when the notifications are the system's (one page for all accounts).
    /// </summary>
    public bool ShowsSystemNotificationSettings => _notifier is { HasSystemSettings: true }
        && (HasWindows ? !UsesOwnNotifications && !IsNotificationAccount : ShowsNotificationChoices);

    public string SystemNotificationText => _localizer[IsNotificationAccount ? "settings.notifications.system.account" : "settings.notifications.system.text"];

    /// <summary>Why the system's page did not open (empty: nothing to say).</summary>
    [ObservableProperty]
    public partial string SystemNotificationStatus { get; private set; } = string.Empty;

    [RelayCommand]
    private void OpenSystemNotifications() =>
        SystemNotificationStatus = _notifier?.OpenSystemSettings(NotificationSource.Of(SelectedNotificationScope?.Account)) == true
            ? string.Empty
            : _localizer["settings.notifications.system.failed"];
}

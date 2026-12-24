// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The accounts of the navigation: their sections, health, pictures and counters, their pages, and the account shown.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>What the last synchronization of an account says about it, shown next to it in the navigation.</summary>
    private void RecordHealth(AccountId accountId, SyncReport report)
    {
        if (Accounts.FirstOrDefault(a => a.Account.Id == accountId) is { } item)
        {
            item.Health = AccountItemViewModel.HealthOf(report);
        }
    }

    /// <summary>
    /// The way out of an account's problem: sign in again or give the password (the account's page in
    /// Settings), or try again now (offline, server error).
    /// </summary>
    [RelayCommand]
    private async Task FixAccountAsync(AccountItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.Health is AccountHealth.SignInRequired or AccountHealth.PasswordRequired)
        {
            await OpenAccountSettingsAsync(item.Account.Id, AccountSettingsSection.Connection);
            return;
        }

        var report = (await SendAndSyncAsync(item.Account.Id, null, null, CancellationToken.None)).Report;
        RecordHealth(item.Account.Id, report);
        if (Mailbox is { } mailbox && (mailbox.Account.Id == item.Account.Id || mailbox.IsUnified))
        {
            ApplyReport(report);
            await mailbox.RefreshFromCacheAsync(CancellationToken.None);
        }

        await RefreshAccountCountersAsync(CancellationToken.None);
    }

    private void ArrangeAccountSections()
    {
        var current = Accounts.FirstOrDefault(a => a.IsCurrent);
        var index = current is null ? Accounts.Count : Accounts.IndexOf(current);
        CurrentAccount = current;
        ListMerge.Apply(AccountsBefore, [.. Accounts.Take(index)], a => a.Account.Id, a => a.Account.Id, a => a, (_, _) => true);
        ListMerge.Apply(AccountsAfter, [.. Accounts.Skip(index + 1)], a => a.Account.Id, a => a.Account.Id, a => a, (_, _) => true);
    }

    // ---- Pictures of the accounts ----

    /// <summary>Shows the picture of each account, from what is on this computer.</summary>
    private async Task ShowAccountPicturesAsync(CancellationToken cancellationToken)
    {
        if (_services.Pictures is not { } pictures)
        {
            return;
        }

        foreach (var item in Accounts.ToList())
        {
            item.ShowPicture(await pictures.GetAsync(item.Account, cancellationToken));
        }
    }

    /// <summary>
    /// Looks up the photos and the icons of the domains in the background (missing or old ones, or all of
    /// them with <paramref name="force"/>), then shows what changed.
    /// </summary>
    internal async Task RefreshAccountPicturesAsync(bool force, CancellationToken cancellationToken)
    {
        if (_services.Pictures is not { } pictures)
        {
            return;
        }

        var changed = false;
        foreach (var item in Accounts.ToList())
        {
            changed |= await pictures.RefreshAsync(item.Account, cancellationToken, force);
        }

        if (changed)
        {
            await ShowAccountPicturesAsync(cancellationToken);
        }
    }

    /// <summary>The "Accounts" page, on an account of the navigation or on the first one.</summary>
    [RelayCommand]
    private Task OpenAccountsAsync(AccountItemViewModel? account) => OpenAccountsPageAsync(account?.Account.Id);

    private async Task OpenAccountsPageAsync(AccountId? select)
    {
        var page = CreateAccountsPage();
        await page.LoadAsync(CancellationToken.None, select);
        page.CloseRequested += (_, _) => RemoveOverlay(page);
        page.AddAccountRequested += (_, _) => AddAccount();
        page.ManageRequested += (_, id) => UiTasks.Observe(OpenAccountSettingsAsync(id, AccountSettingsSection.General));
        Overlay = page;
    }

    /// <summary>The list of the accounts (the Accounts page, and the Accounts section of Settings).</summary>
    private AccountsSettingsViewModel CreateAccountsPage() => new(
        _services.Accounts,
        _services.ManageAccounts,
        _services.Localizer,
        () => ReloadAccountsAsync(null, CancellationToken.None),
        id => Accounts.FirstOrDefault(a => a.Account.Id == id));

    /// <summary>"Settings…" of an account (its menu in the navigation): the dialog of that account only.</summary>
    [RelayCommand]
    private Task OpenAccountSettingsAsync(AccountItemViewModel? item)
    {
        var id = item?.Account.Id ?? Mailbox?.Account.Id;
        return id is { } accountId ? OpenAccountSettingsAsync(accountId, AccountSettingsSection.General) : Task.CompletedTask;
    }

    /// <summary>
    /// Opens the settings of an account on <paramref name="section"/>. Closing it returns to the page it
    /// was opened from (Accounts, Settings), read again, or to the mailbox.
    /// </summary>
    public async Task OpenAccountSettingsAsync(AccountId id, AccountSettingsSection section)
    {
        var account = (await _services.Accounts.ListAsync(CancellationToken.None)).FirstOrDefault(a => a.Id == id);
        if (account is null)
        {
            return;
        }

        var previous = Overlay is AccountsSettingsViewModel or SettingsViewModel ? Overlay : null;
        var dialog = new AccountSettingsViewModel(
            account,
            _services.ManageAccounts,
            _services.Connection,
            _services.OAuth,
            this,
            _services.Localizer,
            () => ReloadAccountsAsync(null, CancellationToken.None),
            canManageSubscriptions: _services.Cleanup is not null,
            pictures: _services.Pictures,
            files: _services.Files,
            editor: _services.HtmlEditor,
            smime: _services.SmimeKeys);
        dialog.Show(section);
        dialog.CloseRequested += (_, _) =>
        {
            dialog.Dispose();
            if (SettingsWindows.FirstOrDefault()?.AccountsSection is { } windowed)
            {
                UiTasks.Observe(windowed.LoadAsync(CancellationToken.None));
            }

            if (!ReferenceEquals(Overlay, dialog))
            {
                return;
            }

            Overlay = previous;
            var page = previous switch
            {
                AccountsSettingsViewModel accounts => accounts,
                SettingsViewModel settings => settings.AccountsSection,
                _ => null,
            };
            if (page is not null)
            {
                UiTasks.Observe(page.LoadAsync(CancellationToken.None));
            }
        };
        dialog.SubscriptionsRequested += (_, _) =>
        {
            dialog.Dispose();
            UiTasks.Observe(OpenSubscriptionsAsync(Accounts.FirstOrDefault(a => a.Account.Id == id)));
        };
        dialog.NotificationsRequested += (_, _) =>
        {
            dialog.Dispose();
            UiTasks.Observe(OpenNotificationSettingsAsync(id, previous as SettingsViewModel));
        };
        Overlay = dialog;
        await dialog.LoadPicturesAsync(CancellationToken.None);
    }

    /// <summary>
    /// The notification settings of one account, in the settings: those the account dialog was opened over
    /// (<paramref name="settings"/>), else their window or page.
    /// </summary>
    private async Task OpenNotificationSettingsAsync(AccountId id, SettingsViewModel? settings)
    {
        Overlay = settings;
        if (settings is null)
        {
            await OpenSettingsAsync(SettingsSection.Notifications);
        }

        OpenedSettings?.ShowNotifications(id);
    }

    [RelayCommand]
    private Task SelectAccountAsync(AccountItemViewModel? item) =>
        item is null || item.Account.Id == Mailbox?.Account.Id ? Task.CompletedTask : ShowAccountAsync(item.Account, CancellationToken.None);

    // Completed once the first mailbox shows what is stored on this computer (or there is none): the loading
    // screen leaves then, while the servers are still being read.
    private readonly TaskCompletionSource _shownFromCache = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when the first mailbox shows its local copy, before any server answers.</summary>
    public Task ShownFromCache => _shownFromCache.Task;

    private async Task ReloadAccountsAsync(AccountId? select, CancellationToken cancellationToken)
    {
        var accounts = await _services.Accounts.ListAsync(cancellationToken);
        foreach (var old in Accounts)
        {
            old.Detach();
        }

        Accounts.Clear();
        foreach (var account in accounts)
        {
            Accounts.Add(new AccountItemViewModel(account, _services.Localizer, _services.Expansion));
        }

        OnPropertyChanged(nameof(HasSeveralAccounts));
        ArrangeAccountSections();
        _services.Notifier.KeepSources([.. accounts.Where(a => a.Notifications is not null).Select(a => a.Id)]);
        await ShowAccountPicturesAsync(cancellationToken);

        // Settings open or kept ready meanwhile list the accounts too: one added or removed appears or goes there as well.
        if ((OpenedSettings ?? ReadySettings)?.AccountsSection is { } listed)
        {
            await listed.LoadAsync(cancellationToken);
        }

        try
        {
            await ShowReloadedAccountsAsync(accounts, select, cancellationToken);
        }
        finally
        {
            // Once the account shown was read: a watch that begins earlier would read it a second time beside it.
            if (_autoSync is not null)
            {
                StartWatchers();
            }
        }
    }

    private async Task ShowReloadedAccountsAsync(IReadOnlyList<Account> accounts, AccountId? select, CancellationToken cancellationToken)
    {
        await RefreshAccountCountersAsync(cancellationToken);

        var target = accounts.FirstOrDefault(a => a.Id == select) ?? accounts.FirstOrDefault(a => a.Id == Mailbox?.Account.Id) ?? (accounts.Count > 0 ? accounts[0] : null);
        if (target is null)
        {
            Mailbox = null;
            NewMessageCommand.NotifyCanExecuteChanged();
            ShowStacksCommand.NotifyCanExecuteChanged();
            _shownFromCache.TrySetResult();
            return;
        }

        await ShowAccountAsync(target, cancellationToken);
    }

    private async Task ShowAccountAsync(Account account, CancellationToken cancellationToken, Domain.Mail.FolderId? folderId = null)
    {
        var mailbox = new MailboxViewModel(account, _services, this);
        mailbox.ShareSortedTally(SortedTally(account.Id));
        var previous = Mailbox;
        if (previous is not null)
        {
            // What waits for its undo delay is applied before the other account is read: nothing comes back.
            await previous.CommitPendingRemovalAsync();
        }

        Mailbox = mailbox;
        previous?.Dispose();
        foreach (var item in Accounts)
        {
            // The account shown is unfolded (it never folds by being opened); the one it replaces folds back.
            var wasCurrent = item.IsCurrent;
            item.IsCurrent = item.Account.Id == account.Id;
            if (item.IsCurrent)
            {
                item.IsExpanded = true;
            }
            else if (wasCurrent)
            {
                item.IsExpanded = false;
            }
        }

        ArrangeAccountSections();
        NewMessageCommand.NotifyCanExecuteChanged();
        ShowStacksCommand.NotifyCanExecuteChanged();
        await mailbox.RefreshFromCacheAsync(cancellationToken);
        if (_shownFromCache.TrySetResult())
        {
            StartupTimeline.Mark("mail shown from the local copy");
        }

        if (folderId is { } id && mailbox.SystemFolders.Concat(mailbox.UserFolders).FirstOrDefault(f => f.Folder.Id == id) is { } folder)
        {
            mailbox.SelectedFolder = folder;
        }

        await SyncNowCommand.ExecuteAsync(null);
    }

    private readonly ReadOrder _counterReads = new();

    private async Task RefreshAccountCountersAsync(CancellationToken cancellationToken)
    {
        var read = _counterReads.Start();
        var current = 0;
        var all = 0;
        var drafts = 0;
        var spam = 0;

        // Every account's folders in one query; a copy of the accounts, which can be reloaded while it runs.
        var accounts = Accounts.ToList();
        var byAccount = (await _services.Mail.GetAllFoldersAsync(cancellationToken)).GroupBy(f => f.AccountId).ToDictionary(g => g.Key, g => g.ToList());
        if (!_counterReads.Shows(read))
        {
            return;
        }

        foreach (var item in accounts)
        {
            IReadOnlyList<Domain.Mail.MailFolder> folders = byAccount.GetValueOrDefault(item.Account.Id) ?? [];

            // Only the rows whose folder changed are touched (none when nothing changed).
            item.ShowFolders(folders);
            var unread = folders.FirstOrDefault(f => f.Role == Domain.Mail.SpecialFolder.Inbox)?.UnreadCount ?? 0;
            all += unread;
            drafts += folders.FirstOrDefault(f => f.Role == Domain.Mail.SpecialFolder.Drafts)?.TotalCount ?? 0;
            spam += folders.FirstOrDefault(f => f.Role == Domain.Mail.SpecialFolder.Junk)?.UnreadCount ?? 0;
            item.UnreadText = unread > 0 ? unread.ToString(_services.Localizer.Culture) : string.Empty;
            if (item.Account.Id == Mailbox?.Account.Id)
            {
                current = unread;
            }
        }

        AllInboxesUnreadText = all > 0 ? all.ToString(_services.Localizer.Culture) : string.Empty;
        UnifiedDraftsText = drafts > 0 ? drafts.ToString(_services.Localizer.Culture) : string.Empty;
        UnifiedSpamText = spam > 0 ? spam.ToString(_services.Localizer.Culture) : string.Empty;
        OnPropertyChanged(nameof(UnifiedAccountsText));
        OnPropertyChanged(nameof(UnifiedTip));
        OnPropertyChanged(nameof(UnifiedAccessibleName));
        if (Mailbox?.IsUnified == true)
        {
            current = all;
        }

        var name = _services.Localizer["app.name"];
        WindowTitle = current > 0 ? _services.Localizer.Format("app.title.unread", ("app", name), ("count", current.ToString(_services.Localizer.Culture))) : name;
    }
}

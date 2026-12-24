// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The pages opened over the mailbox: settings, templates, triage, snoozed, rules, details, clean-up, subscriptions and senders.</summary>
public sealed partial class ShellViewModel
{
    [RelayCommand]
    private Task OpenSettingsAsync() => OpenSettingsAsync(null);

    /// <summary>
    /// The application settings, on <paramref name="section"/> (the first one when null). The pages they lead to
    /// (templates, rules, senders, clean-up, accounts) open over them and come back to them once closed.
    /// </summary>
    private async Task ReopenSettingsAsync(SettingsViewModel restored)
    {
        if (!SettingsWindows.Remove(restored))
        {
            RemoveOverlay(restored);
        }
        else
        {
            restored.Dispose();
        }

        await OpenSettingsAsync(SettingsSection.General);
        if (OpenedSettings is { } opened)
        {
            opened.BackupStatus = restored.BackupStatus;
        }
    }

    public async Task OpenSettingsAsync(SettingsSection? section)
    {
        // Already open in their window: the window comes forward, on the section asked for.
        if (SettingsWindows.FirstOrDefault() is { } open)
        {
            if (section is { } wanted)
            {
                open.Show(wanted);
            }

            open.RequestActivate();
            return;
        }

        if (Services.DeviceTraits.IsPhone)
        {
            await ShowSettingsPageAsync(section);
            return;
        }

        var dialog = await CreateSettingsAsync();
        if (section is { } shown)
        {
            dialog.Show(shown);
        }

        SettingsWindows.Add(dialog);
    }

    // ---- The settings of a phone: a page kept ready, shown at once ----

    /// <summary>
    /// The settings of a phone, built ahead of time (<see cref="PrepareSettingsAsync"/>) and kept once closed, so that they
    /// open at once. Null: built when they are asked for.
    /// </summary>
    [ObservableProperty]
    public partial SettingsViewModel? ReadySettings { get; private set; }

    // Opened and not closed yet, perhaps under a page they led to.
    private bool _settingsOpen;

    /// <summary>Builds the settings of a phone before they are asked for (nothing when they are ready).</summary>
    public async Task PrepareSettingsAsync()
    {
        if (!Services.DeviceTraits.IsPhone || ReadySettings is not null)
        {
            return;
        }

        var prepared = await CreateSettingsAsync();
        if (ReadySettings is null)
        {
            ReadySettings = prepared;
        }
        else
        {
            // Opened meanwhile.
            prepared.Dispose();
        }
    }

    private async Task ShowSettingsPageAsync(SettingsSection? section)
    {
        if (ReadySettings is not { IsUpToDate: true } dialog)
        {
            var outdated = ReadySettings;
            dialog = await CreateSettingsAsync();
            ReadySettings = dialog;
            outdated?.Dispose();
        }
        else if (!ReferenceEquals(Overlay, dialog))
        {
            // From the list of the sections, even left without being closed (a notification opened its message), or
            // still being prepared.
            dialog.Rewind();

            // Shown first: what may have changed (accounts, space used) is read behind.
            UiTasks.Observe(RefreshReadySettingsAsync(dialog));
        }

        if (section is { } shown)
        {
            dialog.Show(shown);
        }

        _settingsOpen = true;
        Overlay = dialog;
    }

    private async Task RefreshReadySettingsAsync(SettingsViewModel dialog)
    {
        dialog.Links = SettingsLinks();
        await dialog.LoadStorageAsync();
        if (dialog.AccountsSection is { } accounts)
        {
            await accounts.LoadAsync(CancellationToken.None);
        }
    }

    private void CloseSettingsPage(SettingsViewModel dialog)
    {
        if (!ReferenceEquals(ReadySettings, dialog))
        {
            RemoveOverlay(dialog);
            return;
        }

        _settingsOpen = false;
        if (ReferenceEquals(Overlay, dialog))
        {
            Overlay = null;
        }

        if (dialog.IsUpToDate)
        {
            dialog.Rewind();
        }
        else
        {
            DropReadySettings();
        }
    }

    /// <summary>What the settings kept ready show was changed elsewhere: they are built again (not while they are open).</summary>
    private void DropOutdatedSettings()
    {
        if (!_settingsOpen && ReadySettings is { IsUpToDate: false })
        {
            DropReadySettings();
        }
    }

    private void DropReadySettings()
    {
        var dropped = ReadySettings;
        ReadySettings = null;
        dropped?.Dispose();
    }

    // ---- What the settings are made of ----

    private async Task<SettingsViewModel> CreateSettingsAsync()
    {
        var windowed = !Services.DeviceTraits.IsPhone;
        var dialog = _services.CreateSettings();
        dialog.Files ??= _services.Files;
        if (windowed)
        {
            dialog.UseShortcuts(Shortcuts);
        }

        dialog.CloseRequested += (_, _) =>
        {
            if (SettingsWindows.Remove(dialog))
            {
                dialog.Dispose();
            }
            else
            {
                CloseSettingsPage(dialog);
            }
        };
        // Settings read from a file: the page is opened again, on the values it now has.
        dialog.Restored += (_, _) => UiTasks.Observe(ReopenSettingsAsync(dialog));
        dialog.AccountsRestored += (_, added) =>
        {
            foreach (var account in added)
            {
                CloseNewAccountToAssistants(account.Id);
            }

            UiTasks.Observe(ReloadAccountsAsync(HasAccounts ? null : added[0].Id, CancellationToken.None));
        };
        UiTasks.Observe(dialog.LoadStorageAsync());
        var accounts = CreateAccountsPage();
        await accounts.LoadAsync(CancellationToken.None);
        accounts.ManageRequested += (_, id) =>
        {
            BringForwardFrom(dialog);
            UiTasks.Observe(OpenAccountSettingsAsync(id, AccountSettingsSection.General));
        };
        accounts.AddAccountRequested += (_, _) =>
        {
            BringForwardFrom(dialog);
            AddAccount();
        };
        dialog.UseNotificationAccounts(_services.ManageAccounts, _services.Notifier);
        dialog.AccountsSection = accounts;
        dialog.Links = SettingsLinks();
        dialog.LinkRequested += (_, link) => UiTasks.Observe(OpenFromSettingsAsync(dialog, link));
        dialog.ShowExample = ShowExampleNotification;
        return dialog;
    }

    /// <summary>The pages the settings lead to, as things are now.</summary>
    private HashSet<SettingsLink> SettingsLinks()
    {
        var links = new HashSet<SettingsLink> { SettingsLink.AddAccount, SettingsLink.ManageAccounts };
        if (HasTemplates)
        {
            links.Add(SettingsLink.Templates);
        }

        if (_services.Rules is not null)
        {
            links.Add(SettingsLink.Rules);
        }

        if (HasSenderLists)
        {
            links.Add(SettingsLink.Senders);
        }

        if (HasCleanup && HasAccounts)
        {
            links.Add(SettingsLink.Cleanup);
        }

        return links;
    }

    /// <summary>A page asked for from the settings window opens in the main window, which comes forward.</summary>
    private void BringForwardFrom(SettingsViewModel settings)
    {
        if (SettingsWindows.Contains(settings))
        {
            ActivateRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A page asked for in the settings: it opens over them, and the settings come back when it closes.</summary>
    private async Task OpenFromSettingsAsync(SettingsViewModel settings, SettingsLink link)
    {
        switch (link)
        {
            case SettingsLink.Templates:
                await OpenTemplatesAsync();
                break;
            case SettingsLink.Rules:
                await OpenRulesAsync(null);
                break;
            case SettingsLink.Senders:
                await OpenSendersAsync();
                break;
            case SettingsLink.Cleanup:
                await OpenCleanupAsync();
                break;
            case SettingsLink.AddAccount:
                AddAccount();
                break;
            case SettingsLink.ManageAccounts:
                await OpenAccountsPageAsync(null);
                break;
        }

        if (SettingsWindows.Contains(settings))
        {
            // The settings stay in their window: the page opens in the main window, brought forward.
            BringForwardFrom(settings);
        }
        else if (Overlay is { } page && !ReferenceEquals(page, settings))
        {
            ReturnTo(settings, page);
        }
    }

    /// <summary>Shows <paramref name="settings"/> again once <paramref name="page"/>, shown over them, is closed.</summary>
    private void ReturnTo(SettingsViewModel settings, ObservableObject page)
    {
        void OnShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(Overlay) || ReferenceEquals(Overlay, page))
            {
                return;
            }

            PropertyChanged -= OnShellChanged;
            if (Overlay is null)
            {
                Overlay = settings;
            }
            else
            {
                settings.Dispose(); // another page took the place: the settings are not coming back
            }
        }

        PropertyChanged += OnShellChanged;
    }

    /// <summary>The "Templates" page: ready-made replies, created and managed here or from the editor.</summary>
    [RelayCommand]
    private async Task OpenTemplatesAsync()
    {
        if (_services.Templates is not { } templates)
        {
            return;
        }

        var page = new TemplatesViewModel(templates, this, _services.Localizer, _services.HtmlEditor, _services.Files);
        await page.LoadAsync(CancellationToken.None);
        page.CloseRequested += (_, _) => RemoveOverlay(page);
        Overlay = page;
    }

    public bool HasTemplates => _services.Templates is not null;

    public bool HasSenderLists => _services.Senders is not null;

    public bool HasCleanup => _services.Cleanup is not null;

    public bool HasSnooze => _services.Snooze is not null;

    /// <summary>Triage of the list shown, one message at a time (the unread ones first, the rest after).</summary>
    [RelayCommand]
    private void OpenTriage()
    {
        if (Mailbox is not { } mailbox || mailbox.Messages.Count == 0)
        {
            return;
        }

        var queue = mailbox.Messages.OrderByDescending(m => m.IsUnread).ToList();
        var page = new TriageViewModel(queue, mailbox.Account, _services.Actions, _services.Snooze, _services.Localizer, _services.Time);
        page.CloseRequested += (_, _) =>
        {
            RemoveOverlay(page);
            UiTasks.Observe(AfterTriageAsync(mailbox, page.ToOpen));
        };
        Overlay = page;
    }

    private async Task AfterTriageAsync(MailboxViewModel mailbox, MessageItemViewModel? open)
    {
        await mailbox.RefreshFromCacheAsync(CancellationToken.None);
        await RefreshSnoozedAsync(CancellationToken.None);
        if (open is not null && mailbox.Messages.FirstOrDefault(m => m.Key == open.Key) is { } shown)
        {
            mailbox.SelectedMessage = shown;
        }
    }

    /// <summary>Snoozed messages of the account shown: the navigation offers them while there are some.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSnoozed), nameof(SnoozedCountText))]
    public partial int SnoozedCount { get; set; }

    public bool HasSnoozed => SnoozedCount > 0;

    public string SnoozedCountText => SnoozedCount.ToString(_services.Localizer.Culture);

    private async Task RefreshSnoozedAsync(CancellationToken cancellationToken)
    {
        if (_services.Snooze is { } snooze && Mailbox is { } mailbox)
        {
            SnoozedCount = (await snooze.ListAsync(mailbox.Account.Id, cancellationToken)).Count;
        }
    }

    /// <summary>Asks when snoozed messages come back (the dialog of "Send later", with its own words).</summary>
    public Task<DateTimeOffset?> ChooseSnoozeTimeAsync()
    {
        var dialog = new ScheduleSendViewModel(_services.Localizer, _services.Time.GetLocalNow().DateTime, null, "snooze", _services.Time.LocalTimeZone);
        return AskAsync(dialog, h => dialog.Closed += h, dialog.Answer);
    }

    /// <summary>"Snooze": the messages acted on leave the list until the time chosen, then come back unread.</summary>
    [RelayCommand]
    private async Task SnoozeAsync()
    {
        if (_services.Snooze is not { } snooze || Mailbox is not { } mailbox || mailbox.ActionKeys is not { Count: > 0 } keys)
        {
            return;
        }

        var dialog = new ScheduleSendViewModel(_services.Localizer, _services.Time.GetLocalNow().DateTime, null, "snooze", _services.Time.LocalTimeZone);
        if (await AskAsync(dialog, h => dialog.Closed += h, dialog.Answer) is not { } until)
        {
            return;
        }

        if (dialog.UnlessReplied)
        {
            await snooze.SnoozeUnlessRepliedAsync(keys, until, CancellationToken.None);
        }
        else
        {
            await snooze.SnoozeAsync(keys, until, CancellationToken.None);
        }

        await mailbox.HideSnoozedAsync(keys);
        await RefreshSnoozedAsync(CancellationToken.None);
        Notify(_services.Localizer.Format(dialog.UnlessReplied ? "snooze.done.unlessReplied" : "snooze.done", ("when", ScheduleSendViewModel.Describe(until.ToLocalTime().DateTime, _services.Localizer))));
    }

    /// <summary>The snoozed messages, with when each one comes back and a way to bring it back now.</summary>
    [RelayCommand]
    private async Task OpenSnoozedAsync()
    {
        if (_services.Snooze is not { } snooze || Mailbox is not { } mailbox)
        {
            return;
        }

        var page = new SnoozedViewModel(snooze, mailbox.Account.Id, _services.Localizer, () => AfterSnoozeChangeAsync(CancellationToken.None));
        await page.LoadAsync(CancellationToken.None);
        page.CloseRequested += (_, _) => RemoveOverlay(page);
        Overlay = page;
    }

    private async Task AfterSnoozeChangeAsync(CancellationToken cancellationToken)
    {
        await RefreshSnoozedAsync(cancellationToken);
        if (Mailbox is { } mailbox)
        {
            await mailbox.RefreshFromCacheAsync(cancellationToken);
        }
    }

    /// <summary>Snoozed messages whose time has come are back, unread (checked with the scheduled sending).</summary>
    public async Task WakeSnoozedAsync(CancellationToken cancellationToken)
    {
        if (_services.Snooze is not { } snooze)
        {
            return;
        }

        var woken = await Task.Run(() => snooze.WakeAsync(cancellationToken), cancellationToken);
        if (woken.Back > 0 || woken.Answered > 0)
        {
            // Out of sight, a line in the window says nothing: they are told as mail that arrives.
            await NotifySnoozedAsync(woken, cancellationToken);
            // The list is shown again first: it clears the message of the status bar.
            await AfterSnoozeChangeAsync(cancellationToken);
            Notify(woken.Back > 0 ? _services.Localizer.Plural("snooze.back", woken.Back) : _services.Localizer.Plural("snooze.answered", woken.Answered));
            return;
        }

        await RefreshSnoozedAsync(cancellationToken);
    }

    public bool HasRules => _services.Rules is not null && _services.Cleanup is not null;

    /// <summary>The "Rules" page of the account shown; <paramref name="sender"/> starts a rule for that sender.</summary>
    public Task OpenRulesAsync(string? sender) => OpenRulesAsync(sender, null);

    /// <summary>
    /// The Rules page of <paramref name="account"/> (the account shown when none is given): a rule belongs to one
    /// account, so a rule started from a message or a stack is written for the account that received it.
    /// </summary>
    public async Task OpenRulesAsync(string? sender, Shirmail.Domain.Accounts.Account? account)
    {
        if (_services.Rules is not { } rules || _services.Cleanup is not { } cleanup || Mailbox is not { } mailbox)
        {
            return;
        }

        var owner = account ?? mailbox.Account;
        var folders = await _services.Mail.GetFoldersAsync(owner.Id, CancellationToken.None);
        var templates = _services.Templates is { } store ? await store.ListAsync(CancellationToken.None) : [];
        var page = new RulesViewModel(rules, cleanup, this, _services.Localizer, owner, folders, () => AfterCleanupAsync(CancellationToken.None), templates);
        await page.LoadAsync(CancellationToken.None);
        if (!string.IsNullOrWhiteSpace(sender))
        {
            page.StartNew(RuleField.From, sender, sender);
        }

        page.CloseRequested += (_, _) => RemoveOverlay(page);
        Overlay = page;
    }

    [RelayCommand]
    private Task OpenRulesPageAsync() => OpenRulesAsync(null);

    /// <summary>"Create a rule" on a message: the Rules page, a new rule for its sender.</summary>
    [RelayCommand]
    private Task CreateRuleFromMessageAsync() => OpenRulesAsync(Mailbox?.SelectedMessage?.Summary.From?.Address, Mailbox?.SelectedMessage?.Owner);

    public bool HasMessageDetails => _services.Headers is not null;

    /// <summary>"Message details" of the message being read: full headers, SPF, DKIM, DMARC and route, read from the server.</summary>
    [RelayCommand]
    private async Task ShowMessageDetailsAsync()
    {
        if (_services.Headers is not { } headers || Mailbox is not { } mailbox || mailbox.Reading.Message is not { } message)
        {
            return;
        }

        var page = new MessageDetailsViewModel(headers, (message.Owner ?? mailbox.Account).Id, message.Summary.Key, message.Subject, message.Summary.Date, _services.Localizer)
        {
            Files = _services.Files,
            Time = _services.Time,
        };
        page.CloseRequested += (_, _) => RemoveOverlay(page);
        Overlay = page;
        await page.LoadAsync(CancellationToken.None);

        // Headers read on request: a forged sender takes away the code card of its message.
        if (page.Report is { } report)
        {
            mailbox.Reading.NoteOrigin(message.Summary.Key, report.Verdict);
        }
    }

    /// <summary>The "Clean-up" page, on the account shown: senders, old and large mail, a report, all on the server.</summary>
    [RelayCommand]
    private Task OpenCleanupAsync() => OpenCleanupAsync(null, null);

    /// <summary>
    /// Clean-up, on the account shown or on <paramref name="account"/>. With a <paramref name="sender"/> (from its
    /// stack), the senders are analysed at once and the list is narrowed to that one.
    /// </summary>
    private async Task OpenCleanupAsync(Shirmail.Domain.Accounts.Account? account, string? sender)
    {
        if (_services.Cleanup is not { } cleanup || Mailbox is not { } mailbox)
        {
            return;
        }

        var page = new CleanupViewModel(cleanup, _services.Senders, _services.Unsubscriber, this, _services.Localizer, _services.Time,
            [.. Accounts.Select(a => a.Account)], account ?? mailbox.Account, () => AfterCleanupAsync(CancellationToken.None))
        {
            Rules = _services.Rules,
        };
        page.CloseRequested += (_, _) => RemoveOverlay(page);
        Overlay = page;
        await page.LoadAsync(CancellationToken.None);
        if (!string.IsNullOrWhiteSpace(sender))
        {
            page.Tab = CleanupTab.Senders;
            page.SenderSearch = sender;
            if (page.Analysis is null && page.AnalyseCommand.CanExecute(null))
            {
                UiTasks.Observe(page.AnalyseCommand.ExecuteAsync(null));
            }
        }
    }

    /// <summary>
    /// "Manage subscriptions" of an account (from its menu in the navigation): its mailing lists, their messages,
    /// leaving them and deleting their messages.
    /// </summary>
    [RelayCommand]
    private async Task OpenSubscriptionsAsync(AccountItemViewModel? item)
    {
        var account = item?.Account ?? Mailbox?.Account;
        if (_services.Cleanup is not { } cleanup || account is null)
        {
            return;
        }

        var page = new SubscriptionsViewModel(cleanup, _services.UnsubscribeWorker, this, _services.Localizer, account);
        page.CloseRequested += (_, _) =>
        {
            page.Dispose();
            if (ReferenceEquals(Overlay, page))
            {
                Overlay = null;
            }
        };
        Overlay = page;
        await page.LoadAsync(CancellationToken.None);
    }

    /// <summary>After a clean-up: the list shown and the counters reflect what left the server.</summary>
    private async Task AfterCleanupAsync(CancellationToken cancellationToken)
    {
        if (Mailbox is { } mailbox)
        {
            await mailbox.RefreshFromCacheAsync(cancellationToken);
        }

        RequestSync();
    }

    /// <summary>The "Blocked and allowed senders" page; each change sorts the mail of every account again.</summary>
    [RelayCommand]
    private async Task OpenSendersAsync()
    {
        if (_services.Senders is not { } senders)
        {
            return;
        }

        var page = new SendersViewModel(senders, _services.Localizer, () => ResortAllAsync(CancellationToken.None));
        await page.LoadAsync(CancellationToken.None);
        page.CloseRequested += (_, _) => RemoveOverlay(page);
        Overlay = page;
    }

    /// <summary>The sender lists changed: every account's inbox and Spam are sorted again, the list shown refreshed.</summary>
    public async Task ResortAllAsync(CancellationToken cancellationToken)
    {
        var moved = 0;
        foreach (var accountId in Accounts.Select(a => a.Account.Id).ToList())
        {
            moved += (await Task.Run(() => SyncAndSort.SortAsync(accountId, cancellationToken), cancellationToken)).Sorted;
        }

        if (moved > 0 && Mailbox is { } mailbox)
        {
            await mailbox.RefreshFromCacheAsync(cancellationToken);
            Notify(_services.Localizer.Plural("senders.sorted", moved));
        }
    }
}

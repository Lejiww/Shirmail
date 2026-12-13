// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The Stacks page: messages grouped by sender (or another grouping), shown in place of the mail view.</summary>
public sealed partial class ShellViewModel : IStacksHost
{
    /// <summary>The Stacks page, created the first time it is shown.</summary>
    [ObservableProperty]
    public partial StacksViewModel? StacksPage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMailShown), nameof(IsMailWithAccounts))]
    public partial bool IsStacksShown { get; set; }

    [RelayCommand(CanExecute = nameof(HasAccounts))]
    private async Task ShowStacksAsync()
    {
        if (!HasAccounts)
        {
            return;
        }

        StacksPage ??= new StacksViewModel(this, _services.Mail, _services.Actions, _services.Sync, _services.Preferences,
            _services.PreferencesStore, _services.Localizer, _services.Time);
        IsCalendarShown = false;
        IsStacksShown = true;
        if (Overlay is not null)
        {
            Overlay = null;
        }

        await StacksPage.LoadAsync();
    }

    IReadOnlyList<Account> IStacksHost.StackAccounts => [.. Accounts.Select(a => a.Account)];

    async Task IStacksHost.OpenStackMessageAsync(AccountId accountId, FolderId folderId, MessageKey key)
    {
        IsStacksShown = false;
        await OpenNotifiedMailAsync(accountId, folderId, key);
    }

    void IStacksHost.WriteTo(AccountId accountId, string address)
    {
        if (Accounts.FirstOrDefault(a => a.Account.Id == accountId) is { } item)
        {
            OpenCompose(_services.Composer.CreateNew(item.Account) with { To = address });
        }
    }

    bool IStacksHost.CanCreateStackRule => HasRules;

    Task IStacksHost.CreateStackRuleAsync(AccountId accountId, string sender) =>
        OpenRulesAsync(sender, Accounts.Select(a => a.Account).FirstOrDefault(a => a.Id == accountId));

    bool IStacksHost.CanOpenStackCleanup => HasCleanup;

    Task IStacksHost.OpenStackCleanupAsync(AccountId accountId, string? sender) =>
        OpenCleanupAsync(Accounts.Select(a => a.Account).FirstOrDefault(a => a.Id == accountId), sender);

    async Task IStacksHost.RefreshAfterStackChangeAsync()
    {
        await RefreshAccountCountersAsync(CancellationToken.None);
        if (Mailbox is { } mailbox)
        {
            await mailbox.RefreshFromCacheAsync(CancellationToken.None);
        }
    }

    /// <summary>A folder or a view picked in the navigation leaves the Stacks page for the mail view.</summary>
    public void LeaveStacks()
    {
        if (IsStacksShown)
        {
            IsStacksShown = false;
        }
    }
}

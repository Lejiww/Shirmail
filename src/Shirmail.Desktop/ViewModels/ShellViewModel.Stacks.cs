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
            _services.PreferencesStore, _services.Localizer, _services.Time, _services.Senders, _services.ContactNames);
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
        // The mail view offers the way back to the stack the message came from.
        CanReturnToStacks = true;
    }

    void IStacksHost.LeaveStacks() => LeaveStacks();

    /// <summary>A message was opened from the Stacks page: the mail view shows "Back to Stacks" until the user goes elsewhere.</summary>
    [ObservableProperty]
    public partial bool CanReturnToStacks { get; private set; }

    /// <summary>Back to the Stacks page, on the stack it was left on.</summary>
    [RelayCommand]
    private Task ReturnToStacksAsync() => ShowStacksAsync();

    [RelayCommand]
    private void DismissReturnToStacks() => CanReturnToStacks = false;

    partial void OnIsStacksShownChanged(bool value)
    {
        if (value)
        {
            CanReturnToStacks = false;
        }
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

    /// <summary>Leaves the Stacks page for the mail view, on the folder shown before.</summary>
    [RelayCommand]
    public void LeaveStacks()
    {
        if (IsStacksShown)
        {
            IsStacksShown = false;
        }
    }

    /// <summary>
    /// A folder or a view was picked in the navigation: the mail view shows it, whatever page was open (Stacks
    /// included, even on the folder already selected), and the way back to Stacks is no longer offered.
    /// </summary>
    public void OnNavigated()
    {
        LeaveStacks();
        CanReturnToStacks = false;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A snoozed message: who, what, and when it comes back.</summary>
public sealed record SnoozedRowViewModel(MessageKey Key, string Sender, string Subject, string BackText);

/// <summary>The "Snoozed" page: the messages waiting to come back, each one can come back now.</summary>
public sealed partial class SnoozedViewModel(SnoozeMessages snooze, AccountId accountId, Localizer localizer, Func<Task> afterChange) : ObservableObject, IOverlayPage
{
    void IOverlayPage.RequestClose() => Close();

    public event EventHandler? CloseRequested;

    public ObservableCollection<SnoozedRowViewModel> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var conditional = await snooze.ListUnlessRepliedAsync(accountId, cancellationToken);
        var rows = (await snooze.ListAsync(accountId, cancellationToken)).Select(entry => new SnoozedRowViewModel(
            entry.Message.Key,
            entry.Message.From?.Name ?? entry.Message.From?.Address ?? string.Empty,
            string.IsNullOrWhiteSpace(entry.Message.Subject) ? localizer["message.subject.empty"] : entry.Message.Subject,
            localizer.Format(conditional.Contains(entry.Message.Key) ? "snooze.backAt.unlessReplied" : "snooze.backAt", ("when", ScheduleSendViewModel.Describe(entry.Until.ToLocalTime().DateTime, localizer))))).ToList();

        // Rows still there keep their place, selection and focus (a message brought back leaves alone).
        ListMerge.Apply(Items, rows, r => r.Key, r => r.Key, r => r, (shown, row) => shown == row);
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private async Task BringBackAsync(SnoozedRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        await snooze.BringBackAsync(accountId, [row.Key], CancellationToken.None);
        await LoadAsync(CancellationToken.None);
        await afterChange();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);
}

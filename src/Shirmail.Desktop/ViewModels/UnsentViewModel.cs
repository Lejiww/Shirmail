// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Compose;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

public enum UnsentKind
{
    Draft,

    /// <summary>A draft that leaves on its own at a chosen time ("Send later").</summary>
    Scheduled,
    Queued,
    Sending,
    Failed,
    Uncertain,
}

/// <summary>A local draft or an outbox message, with the actions that make sense for its state.</summary>
public sealed class UnsentItemViewModel
{
    private readonly Localizer _localizer;

    public UnsentItemViewModel(Draft draft, Localizer localizer, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(localizer);
        _localizer = localizer;
        Draft = draft;
        Kind = draft.ScheduledAt is null ? UnsentKind.Draft : UnsentKind.Scheduled;
        Subject = string.IsNullOrWhiteSpace(draft.Subject) ? localizer["message.subject.empty"] : draft.Subject;
        Recipients = string.IsNullOrWhiteSpace(draft.To) ? localizer["unsent.noRecipient"] : draft.To;
        StatusText = draft.ScheduledAt is { } at
            ? localizer.Format("unsent.status.Scheduled", ("when", ScheduleSendViewModel.Describe(at.ToLocalTime().DateTime, localizer)))
            : localizer["unsent.status.Draft"];
        TimeText = DisplayFormat.ListTime(draft.UpdatedAt, now, localizer);
    }

    public UnsentItemViewModel(OutboxItem item, Localizer localizer, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(localizer);
        _localizer = localizer;
        Outbox = item;
        Kind = item.State switch
        {
            OutboxState.Queued => UnsentKind.Queued,
            OutboxState.Sending => UnsentKind.Sending,
            OutboxState.Failed => UnsentKind.Failed,
            _ => UnsentKind.Uncertain,
        };
        Subject = string.IsNullOrWhiteSpace(item.Subject) ? localizer["message.subject.empty"] : item.Subject;
        Recipients = item.RecipientsText;
        StatusText = localizer[$"unsent.status.{Kind}"];
        TimeText = DisplayFormat.ListTime(item.CreatedAt, now, localizer);
    }

    public Draft? Draft { get; }

    public OutboxItem? Outbox { get; }

    public UnsentKind Kind { get; }

    public string Subject { get; }

    public string Recipients { get; }

    public string StatusText { get; }

    public string TimeText { get; }

    /// <summary>What a screen reader announces for the row: state, recipients, subject and time.</summary>
    public string AccessibleName => DisplayText.List(_localizer, StatusText, Recipients, Subject, TimeText);

    public IconKind Icon => Kind switch
    {
        UnsentKind.Draft => IconKind.Draft,
        UnsentKind.Scheduled => IconKind.Snoozed,
        UnsentKind.Failed => IconKind.Error,
        UnsentKind.Uncertain => IconKind.Warning,
        _ => IconKind.Sent,
    };

    public string IconBrushKey => Kind switch
    {
        UnsentKind.Failed => "Brush.Error",
        UnsentKind.Uncertain => "Brush.Warning",
        UnsentKind.Scheduled => "Brush.Primary",
        _ => "Brush.Icon",
    };

    public bool CanEdit => Kind is UnsentKind.Draft or UnsentKind.Scheduled;

    public bool CanSendNow => Kind == UnsentKind.Scheduled;

    public bool CanRetry => Kind is UnsentKind.Failed or UnsentKind.Uncertain;

    public bool CanConfirmDelivered => Kind == UnsentKind.Uncertain;

    public bool CanDiscard => Kind != UnsentKind.Sending;

    /// <summary>Identity of the row in the list: the outbox message or the draft it shows.</summary>
    internal (bool IsDraft, long Id) Key => Draft is { } draft ? (true, draft.Id.Value) : (false, Outbox!.Id);

    /// <summary>Same entry, shown the same way: the row on screen can stay.</summary>
    internal bool LooksLike(UnsentItemViewModel other) =>
        Key == other.Key && Kind == other.Kind && Subject == other.Subject && Recipients == other.Recipients
        && StatusText == other.StatusText && TimeText == other.TimeText && Version == other.Version;

    // What changes when a draft is saved again or an outbox message is tried again (their contents are not compared).
    private (DateTimeOffset?, DateTimeOffset?, OutboxState?, int, string?) Version => Draft is { } draft
        ? (draft.UpdatedAt, draft.ScheduledAt, null, 0, null)
        : (Outbox!.NotBefore, Outbox.CreatedAt, Outbox.State, Outbox.Attempts, Outbox.LastError);
}

/// <summary>Drafts and outbox of one account ("Outbox" entry of the navigation).</summary>
public sealed partial class UnsentViewModel : ObservableObject
{
    private readonly Account _account;
    private readonly Composer _composer;
    private readonly OutboxActions _outbox;
    private readonly IShellFeedback _feedback;
    private readonly Localizer _localizer;
    private readonly TimeProvider _time;

    public UnsentViewModel(Account account, Composer composer, OutboxActions outbox, IShellFeedback feedback, Localizer localizer, TimeProvider time)
    {
        _account = account;
        _composer = composer;
        _outbox = outbox;
        _feedback = feedback;
        _localizer = localizer;
        _time = time;
    }

    /// <summary>Sends a scheduled draft at once ("Send now").</summary>
    public SendMessage? Send { get; init; }

    public ObservableCollection<UnsentItemViewModel> Items { get; } = [];

    public bool HasItems => Items.Count > 0;

    public string CountText => Items.Count > 0 ? Items.Count.ToString(_localizer.Culture) : string.Empty;

    public bool NeedsAttention => Items.Any(i => i.Kind is UnsentKind.Failed or UnsentKind.Uncertain);

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var outbox = await _outbox.ListAsync(_account.Id, cancellationToken);
        var drafts = await _composer.ListAsync(_account.Id, cancellationToken);
        UnsentItemViewModel[] rows =
        [
            .. outbox.OrderBy(i => i.State == OutboxState.Queued ? 1 : 0).ThenByDescending(i => i.CreatedAt).Select(i => new UnsentItemViewModel(i, _localizer, now)),
            .. drafts.Select(d => new UnsentItemViewModel(d, _localizer, now)),
        ];

        // Refreshed after every synchronization: unchanged rows stay, with their selection and focus.
        ListMerge.Apply(Items, rows, i => i.Key, r => r.Key, r => r, (shown, row) => shown.LooksLike(row));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(NeedsAttention));
    }

    [RelayCommand]
    private void Edit(UnsentItemViewModel? item)
    {
        if (item?.Draft is { } draft)
        {
            _feedback.OpenCompose(draft, ComposeKind.Draft);
        }
    }

    /// <summary>A scheduled draft leaves now instead of at its time.</summary>
    [RelayCommand]
    private async Task SendNowAsync(UnsentItemViewModel? item)
    {
        if (item is not { CanSendNow: true, Draft: { } draft } || Send is null)
        {
            return;
        }

        var result = await Send.ExecuteAsync(draft with { ScheduledAt = null }, CancellationToken.None);
        if (result.Accepted)
        {
            _feedback.ReportSent(ComposeViewModel.SentRecipients(draft), draft.Subject, result.Delivery is { Sent: > 0, Waiting: 0, NeedsAttention: 0 });
        }
        else
        {
            _feedback.Notify(_localizer[$"compose.error.{result.Validation}"]);
        }

        await RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task RetryAsync(UnsentItemViewModel? item)
    {
        if (item?.Outbox is not { } outbox || !item.CanRetry)
        {
            return;
        }

        if (item.Kind == UnsentKind.Uncertain && !await _feedback.ConfirmAsync(
                _localizer["unsent.retry.title"], _localizer["unsent.retry.message"], _localizer["unsent.retry.confirm"], destructive: false))
        {
            return;
        }

        var delivery = await _outbox.RetryAsync(outbox.Id, CancellationToken.None);
        _feedback.ReportSent(outbox.RecipientsText, outbox.Subject, delivery is { Sent: > 0 });
        await RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task ConfirmDeliveredAsync(UnsentItemViewModel? item)
    {
        if (item?.Outbox is { } outbox && await _outbox.ConfirmDeliveredAsync(outbox.Id, CancellationToken.None))
        {
            await RefreshAsync(CancellationToken.None);
        }
    }

    [RelayCommand]
    private async Task DiscardAsync(UnsentItemViewModel? item)
    {
        if (item is null || !item.CanDiscard || !await _feedback.ConfirmAsync(
                _localizer["compose.discard.title"], _localizer["unsent.discard.message"], _localizer["compose.discard.confirm"], destructive: true))
        {
            return;
        }

        if (item.Draft is { } draft)
        {
            await _composer.DiscardAsync(draft.Id, CancellationToken.None);
        }
        else if (item.Outbox is { } outbox)
        {
            await _outbox.DiscardAsync(outbox.Id, CancellationToken.None);
        }

        await RefreshAsync(CancellationToken.None);
    }
}

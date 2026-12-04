// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>What the triage did with a message (for its summary at the end).</summary>
public enum TriageChoice
{
    Archive,
    Trash,
    Spam,
    Snooze,
    Keep,
    Skip,
}

/// <summary>
/// Triage: the messages of the list, one at a time and large, a key per decision — E archive, Delete to the Trash,
/// S spam, Z snooze until tomorrow morning, Space keep (marked read), → skip, Enter open, Esc stop. Each decision is
/// the usual action (offline queue, server first); the end says what was done.
/// </summary>
public sealed partial class TriageViewModel : ObservableObject, IOverlayPage
{
    private readonly IReadOnlyList<MessageItemViewModel> _queue;
    private readonly MessageActions _actions;
    private readonly SnoozeMessages? _snooze;
    private readonly Localizer _localizer;
    private readonly TimeProvider _time;
    private readonly Account _account;
    private readonly Dictionary<TriageChoice, int> _done = [];
    private int _index;

    public TriageViewModel(IReadOnlyList<MessageItemViewModel> queue, Account account, MessageActions actions, SnoozeMessages? snooze, Localizer localizer, TimeProvider time)
    {
        _queue = queue;
        _account = account;
        _actions = actions;
        _snooze = snooze;
        _localizer = localizer;
        _time = time;
        Show();
    }

    public event EventHandler? CloseRequested;

    /// <summary>"Open" was asked: the message to show in the reading pane once the triage closes.</summary>
    public MessageItemViewModel? ToOpen { get; private set; }

    public MessageItemViewModel? Current => _index < _queue.Count ? _queue[_index] : null;

    public bool IsFinished => Current is null;

    public bool HasCurrent => Current is not null;

    public bool CanSnooze => _snooze is not null;

    [ObservableProperty]
    public partial string ProgressText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double ProgressRatio { get; set; }

    [ObservableProperty]
    public partial string LastText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    public string DateText => Current?.Summary.Date.ToLocalTime().ToString("f", _localizer.Culture) ?? string.Empty;

    private void Show()
    {
        ProgressText = _localizer.Format("triage.progress", ("left", Math.Max(0, _queue.Count - _index).ToString(_localizer.Culture)), ("total", _queue.Count.ToString(_localizer.Culture)));
        ProgressRatio = _queue.Count == 0 ? 1 : (double)_index / _queue.Count;
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(HasCurrent));
        OnPropertyChanged(nameof(DateText));
        if (IsFinished)
        {
            SummaryText = _done.Count == 0
                ? _localizer["triage.summary.none"]
                : DisplayText.Dotted(_localizer, _done.OrderBy(d => d.Key).Select(d => _localizer.Plural($"triage.summary.{d.Key}", d.Value)));
        }
    }

    // A decision is on its way: a second key pressed meanwhile is ignored, never applied to the same message twice.
    private bool _busy;

    private async Task DecideAsync(TriageChoice choice)
    {
        if (_busy || Current is not { } item)
        {
            return;
        }

        _busy = true;
        var index = _index;
        try
        {
            var account = item.Owner?.Id ?? _account.Id;
            var keys = item.Keys;
            var result = choice switch
            {
                TriageChoice.Archive => await _actions.ArchiveAsync(account, keys, CancellationToken.None),
                TriageChoice.Trash => await _actions.DeleteAsync(account, keys, permanentConfirmed: false, CancellationToken.None),
                TriageChoice.Spam => await _actions.MarkSpamAsync(account, keys, CancellationToken.None),
                TriageChoice.Keep when item.IsUnread => await _actions.MarkReadAsync(account, keys, true, CancellationToken.None),
                _ => new ActionResult(ActionStatus.Applied),
            };
            if (!result.Succeeded)
            {
                // No Archive or Spam folder, for instance: said, and the message stays here.
                LastText = _localizer[choice switch
                {
                    TriageChoice.Archive => "action.noTarget.Archive",
                    TriageChoice.Spam => "action.noTarget.Junk",
                    TriageChoice.Trash => "action.noTarget.Trash",
                    _ => "action.noTarget.None",
                }];
                return;
            }

            if (choice == TriageChoice.Snooze && _snooze is not null)
            {
                var zone = _time.LocalTimeZone;
                var tomorrow = _time.GetLocalNow().Date.AddDays(1).AddHours(ScheduleSendViewModel.MorningHour);
                await _snooze.SnoozeAsync(keys, new DateTimeOffset(tomorrow, zone.GetUtcOffset(tomorrow)), CancellationToken.None);
            }

            _done[choice] = _done.GetValueOrDefault(choice) + 1;
            LastText = _localizer.Format($"triage.last.{choice}", ("subject", item.Subject));
            _index = index + 1;
            Show();
        }
        finally
        {
            _busy = false;
        }
    }

    [RelayCommand]
    private Task ArchiveAsync() => DecideAsync(TriageChoice.Archive);

    [RelayCommand]
    private Task TrashAsync() => DecideAsync(TriageChoice.Trash);

    [RelayCommand]
    private Task SpamAsync() => DecideAsync(TriageChoice.Spam);

    [RelayCommand]
    private Task SnoozeAsync() => CanSnooze ? DecideAsync(TriageChoice.Snooze) : Task.CompletedTask;

    [RelayCommand]
    private Task KeepAsync() => DecideAsync(TriageChoice.Keep);

    [RelayCommand]
    private Task SkipAsync() => DecideAsync(TriageChoice.Skip);

    [RelayCommand]
    private void Open()
    {
        ToOpen = Current;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    void IOverlayPage.RequestClose() => Close();
}

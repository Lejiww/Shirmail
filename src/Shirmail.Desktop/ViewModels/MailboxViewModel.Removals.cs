// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Moves, archives, spam and deletions taken off the list at once, applied after their undo delay.</summary>
public sealed partial class MailboxViewModel
{
    /// <summary>What an undoable action says it did, and how to check first that it can be done.</summary>
    private sealed record UndoText(string Key, Func<AccountId, Task<bool>> TargetExists, string? Folder = null);

    /// <summary>A move, archive, spam or delete waiting for its undo delay to end.</summary>
    private sealed class PendingRemoval(IReadOnlyList<(MessageItemViewModel Item, int Index)> rows, Func<AccountId, IReadOnlyList<MessageKey>, Task<ActionResult>> action, string missingTargetKey)
    {
        public IReadOnlyList<(MessageItemViewModel Item, int Index)> Rows { get; } = rows;

        public Func<AccountId, IReadOnlyList<MessageKey>, Task<ActionResult>> Action { get; } = action;

        public string MissingTargetKey { get; } = missingTargetKey;

        /// <summary>Completed when the action is applied or undone (ends the delay early).</summary>
        public TaskCompletionSource Settled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The bar offering to undo it.</summary>
        public object? Offer { get; set; }
    }

    private readonly TimeSpan _undoWindow;
    private PendingRemoval? _pendingRemoval;

    // Rows taken off the list while their action can be undone: a refresh must not bring them back.
    private readonly HashSet<MessageKey> _hidden = [];

    /// <summary>An action is waiting for its undo delay (closing the window applies it first).</summary>
    public bool HasPendingRemoval => _pendingRemoval is not null;

    private IReadOnlyList<MessageSummary> Visible(IReadOnlyList<MessageSummary> page) =>
        _hidden.Count == 0 ? page : [.. page.Where(s => !_hidden.Contains(s.Key))];

    private async Task<bool> HasFolderAsync(AccountId account, SpecialFolder role) =>
        (await _queries.GetFoldersAsync(account, CancellationToken.None)).Any(f => f.Role == role && f.IsSelectable);

    private Task RemoveAsync(Func<AccountId, IReadOnlyList<MessageKey>, Task<ActionResult>> action, string missingTargetKey, UndoText? undo) =>
        RemoveAsync(Targets, action, missingTargetKey, undo);

    /// <summary>A removal applied at once, without undo, with the action given (tests).</summary>
    internal Task RemoveNowAsync(IReadOnlyList<MessageItemViewModel> items, Func<AccountId, IReadOnlyList<MessageKey>, Task<ActionResult>> action) =>
        RemoveAsync(items, action, "action.noTarget.None");

    /// <summary>A change shown at once on the rows, then made by <paramref name="apply"/> (tests).</summary>
    internal Task ChangeRowsAsync(List<MessageItemViewModel> rows, Func<MessageItemViewModel, MessageSummary> change, Func<Task<bool>> apply) =>
        ApplyOptimisticAsync(rows, change, apply);

    /// <summary>
    /// Applies a move, archive, spam or delete to <paramref name="items"/>, one request per account, and takes
    /// them off the list. With <paramref name="undo"/>, the rows leave the list at once but the action waits
    /// for the undo delay; then (or when another action, another folder or closing comes first) it is applied.
    /// </summary>
    private async Task RemoveAsync(IReadOnlyList<MessageItemViewModel> items, Func<AccountId, IReadOnlyList<MessageKey>, Task<ActionResult>> action, string missingTargetKey, UndoText? undo = null)
    {
        if (items.Count == 0)
        {
            return;
        }

        if (undo is null || _undoWindow <= TimeSpan.Zero)
        {
            // Off the list at once; rows the action could not apply to (folder gone) come back afterwards.
            foreach (var item in items)
            {
                _hidden.Add(item.Key);
            }

            TakeOff(items, FirstIndex(items));
            await ApplyAndShowAsync(items, action, missingTargetKey);
            return;
        }

        // A missing Archive or Spam folder is said now, not once the delay is over.
        foreach (var account in items.Select(i => AccountOf(i).Id).Distinct())
        {
            if (!await undo.TargetExists(account))
            {
                _feedback.Notify(_localizer[missingTargetKey]);
                return;
            }
        }

        await CommitPendingRemovalAsync();
        var rows = items.Select(i => (Item: i, Index: Messages.IndexOf(i))).Where(r => r.Index >= 0).OrderBy(r => r.Index).ToList();
        var pending = new PendingRemoval(rows.Count == items.Count ? rows : [.. items.Select(i => (i, Messages.IndexOf(i)))], action, missingTargetKey);
        foreach (var item in items)
        {
            _hidden.Add(item.Key);
        }

        TakeOff(items, FirstIndex(items));
        _pendingRemoval = pending;
        OnPropertyChanged(nameof(HasPendingRemoval));
        pending.Offer = _feedback.OfferUndo(_localizer.Plural(undo.Key, items.Count, ("folder", undo.Folder ?? string.Empty)), () => UiTasks.Observe(UndoRemovalAsync(pending)));
        UiTasks.Observe(CommitLaterAsync(pending));
    }

    private async Task CommitLaterAsync(PendingRemoval pending)
    {
        await Task.WhenAny(Task.Delay(_undoWindow, _time), pending.Settled.Task);
        if (ReferenceEquals(_pendingRemoval, pending))
        {
            await CommitPendingRemovalAsync();
        }
    }

    /// <summary>The bar's close button: applies the action now instead of waiting.</summary>
    [RelayCommand]
    private Task ApplyPendingRemovalAsync() => CommitPendingRemovalAsync();

    /// <summary>Applies the action waiting for its undo delay, if any.</summary>
    public async Task CommitPendingRemovalAsync()
    {
        if (TakePendingRemoval() is not { } pending)
        {
            return;
        }

        await ApplyAndShowAsync([.. pending.Rows.Select(r => r.Item)], pending.Action, pending.MissingTargetKey);
    }

    /// <summary>Ends the wait of the action pending, if any (applied or undone next): its undo bar goes.</summary>
    private PendingRemoval? TakePendingRemoval()
    {
        if (_pendingRemoval is not { } pending)
        {
            return null;
        }

        _pendingRemoval = null;
        OnPropertyChanged(nameof(HasPendingRemoval));
        pending.Settled.TrySetResult();
        _feedback.WithdrawUndo(pending.Offer);
        return pending;
    }

    /// <summary>
    /// Applies the action to rows already off the list. Whatever happens (refused, folder gone, failure), the rows
    /// stop being hidden, and those it was not applied to are shown again.
    /// </summary>
    private async Task ApplyAndShowAsync(IReadOnlyList<MessageItemViewModel> items, Func<AccountId, IReadOnlyList<MessageKey>, Task<ActionResult>> action, string missingTargetKey)
    {
        IReadOnlyList<MessageItemViewModel>? removed = null;
        try
        {
            removed = await ApplyRemovalAsync(items, action, missingTargetKey);
        }
        finally
        {
            foreach (var item in items)
            {
                _hidden.Remove(item.Key);
            }

            if (!_disposed)
            {
                if (removed is null || removed.Count < items.Count)
                {
                    // Not applied (folder gone meanwhile, or a failure): those messages are shown again.
                    await LoadListAsync(keepLoaded: true, CancellationToken.None);
                }

                await RefreshFolderCountersAsync();
            }
        }
    }

    /// <summary>Puts the rows back where they were; nothing was sent to the server or changed in the cache.</summary>
    private Task UndoRemovalAsync(PendingRemoval pending)
    {
        if (!ReferenceEquals(_pendingRemoval, pending))
        {
            return Task.CompletedTask;
        }

        TakePendingRemoval();
        UpdateMessages(() =>
        {
            foreach (var (item, index) in pending.Rows)
            {
                _hidden.Remove(item.Key);
                if (!Messages.Contains(item))
                {
                    Messages.Insert(Math.Clamp(index, 0, Messages.Count), item);
                }
            }
        });

        // On a phone the list was given back (TakeOff): it stays, with the rows in their place.
        if (!DeviceTraits.IsPhone && pending.Rows.Count > 0)
        {
            SelectedMessage = pending.Rows[0].Item;
        }

        return Task.CompletedTask;
    }

    private int FirstIndex(IReadOnlyList<MessageItemViewModel> items) =>
        items.Select(i => Messages.IndexOf(i)).Where(i => i >= 0).DefaultIfEmpty(0).Min();

    /// <summary>
    /// Takes rows off the list and selects the message that took the place of the first one. On a phone, a message is a
    /// page over the list: the list comes back instead, with the undo bar, and no message is opened (and read) unasked.
    /// </summary>
    private void TakeOff(IReadOnlyList<MessageItemViewModel> removed, int index)
    {
        if (removed.Count == 0)
        {
            return;
        }

        var shownTakenOff = SelectedMessage is { } shown && removed.Contains(shown);
        UpdateMessages(() =>
        {
            foreach (var item in removed)
            {
                Messages.Remove(item);
            }
        });

        // Ticked rows dealt with: the ticks are cleared and no message opens in their place.
        if (IsPicking)
        {
            StopPicking();
            return;
        }

        // The message shown was taken off: the next one takes its place. A row dealt with from its own menu,
        // without being opened, leaves the message shown (or none) as it was.
        if (!shownTakenOff)
        {
            return;
        }

        SelectedMessage = DeviceTraits.IsPhone || Messages.Count == 0 ? null : Messages[Math.Min(index, Messages.Count - 1)];
    }

    /// <summary>Runs the action, one request per account; returns the rows it applied to.</summary>
    private async Task<IReadOnlyList<MessageItemViewModel>> ApplyRemovalAsync(IReadOnlyList<MessageItemViewModel> items, Func<AccountId, IReadOnlyList<MessageKey>, Task<ActionResult>> action, string missingTargetKey)
    {
        var (removed, missing) = await RunActionAsync(items, action);
        if (missing)
        {
            _feedback.Notify(_localizer[missingTargetKey]);
        }

        return removed;
    }

    /// <summary>The action itself, one request per account, without touching the list: the rows it applied to.</summary>
    private async Task<(IReadOnlyList<MessageItemViewModel> Removed, bool Missing)> RunActionAsync(IReadOnlyList<MessageItemViewModel> items, Func<AccountId, IReadOnlyList<MessageKey>, Task<ActionResult>> action)
    {
        var removed = new List<MessageItemViewModel>();
        var missing = false;
        foreach (var group in items.GroupBy(i => AccountOf(i).Id))
        {
            var result = await action(group.Key, [.. group.SelectMany(i => i.Keys)]);
            if (result.Status == ActionStatus.TargetFolderMissing)
            {
                missing = true;
                continue;
            }

            if (result.Status == ActionStatus.ConfirmationRequired)
            {
                continue;
            }

            removed.AddRange(group);
        }

        return (removed, missing);
    }
}

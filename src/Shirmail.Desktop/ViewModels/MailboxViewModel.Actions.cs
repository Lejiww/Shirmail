// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Desktop.Services;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Actions on the rows selected or the message shown: star, read, archive, spam, move, delete.</summary>
public sealed partial class MailboxViewModel
{
    /// <summary>The messages the list actions would apply to (the selected rows, or the message shown).</summary>
    public IReadOnlyList<MessageKey> ActionKeys => [.. Targets.SelectMany(t => t.Keys)];

    /// <summary>Snoozed messages leave the list at once (they come back on their own).</summary>
    public async Task HideSnoozedAsync(IReadOnlyList<MessageKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var gone = Messages.Where(m => m.Keys.Any(keys.Contains)).ToList();
        if (gone.Count == 0)
        {
            return;
        }

        TakeOff(gone, FirstIndex(gone));
        await RefreshFolderCountersAsync();
    }

    private IReadOnlyList<MessageItemViewModel> _selection = [];

    /// <summary>Rows selected in the list (Ctrl+click, Shift+click, Ctrl+A), reported by the view.</summary>
    public IReadOnlyList<MessageItemViewModel> SelectedMessages => _selection;

    /// <summary>Several rows selected: the reading pane shows the selection and its actions instead of a message.</summary>
    public bool HasMultipleSelection => _selection.Count > 1;

    public string SelectionText => _localizer.Plural("selection.count", _selection.Count);

    /// <summary>Called by the view when the selection of the list changes.</summary>
    public void SetSelection(IReadOnlyList<MessageItemViewModel> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _selection = [.. items];
        OnPropertyChanged(nameof(SelectedMessages));
        OnPropertyChanged(nameof(HasMultipleSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(IsPicking));
        OnPropertyChanged(nameof(SelectionHasUnread));
    }

    /// <summary>A selected row is unread: marking the selection marks it read, otherwise unread.</summary>
    public bool SelectionHasUnread => _selection.Any(item => item.IsUnread);

    private bool _picking;

    /// <summary>
    /// Rows ticked one by one with a finger (a phone), none of them opened: the list actions apply to them, even
    /// to a single one, until the ticks are cleared.
    /// </summary>
    public bool IsPicking => _picking && _selection.Count > 0;

    /// <summary>Ticks or unticks a row, keeping the others ticked.</summary>
    [RelayCommand]
    private void TogglePick(MessageItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        _menuTarget = null;
        item.IsPicked = !item.IsPicked;
        _picking = true;
        SetSelection([.. Messages.Where(m => m.IsPicked)]);
        if (_selection.Count == 0)
        {
            _picking = false;
            OnPropertyChanged(nameof(IsPicking));
        }
    }

    /// <summary>Ticks every row of the list.</summary>
    [RelayCommand]
    private void PickAll()
    {
        foreach (var item in Messages)
        {
            item.IsPicked = true;
        }

        _picking = true;
        SetSelection([.. Messages]);
    }

    /// <summary>Clears every tick: the list goes back to opening the row touched.</summary>
    [RelayCommand]
    private void StopPicking()
    {
        foreach (var item in Messages)
        {
            item.IsPicked = false;
        }

        _picking = false;
        SetSelection([]);
    }

    private MessageItemViewModel? _menuTarget;

    /// <summary>
    /// The row whose own menu was opened by a long press (a phone): the menu's actions apply to that row, which is
    /// not opened. Forgotten when another row is touched, ticked or opened.
    /// </summary>
    public MessageItemViewModel? MenuTarget
    {
        get => _menuTarget;
        set => _menuTarget = value;
    }

    /// <summary>What the list actions apply to: the row of a long press, the ticked or selected rows, or the message shown.</summary>
    private IReadOnlyList<MessageItemViewModel> Targets => ActionTargets;

    /// <summary>The messages an action chosen now would apply to (a menu says which).</summary>
    public IReadOnlyList<MessageItemViewModel> ActionTargets =>
        _menuTarget is { } row ? [row]
        : IsPicking || _selection.Count > 1 ? _selection
        : SelectedMessage is { } item ? [item] : [];

    [RelayCommand]
    private async Task ToggleStarAsync(MessageItemViewModel? item)
    {
        // The star of a row stars that row, unless it is part of a larger selection: then all of it.
        IReadOnlyList<MessageItemViewModel> targets = item is not null && !(_selection.Count > 1 && _selection.Contains(item)) ? [item] : Targets;
        if (targets.Count == 0)
        {
            return;
        }

        // Starring a conversation stars its newest message; unstarring clears every star of the conversation.
        var flagged = targets.Any(t => !t.IsFlagged);
        var changing = targets.Where(t => t.IsFlagged != flagged).ToList();
        await ApplyOptimisticAsync(
            changing,
            target => target.Summary with
            {
                Flags = flagged ? target.Summary.Flags | MessageMarks.Flagged : target.Summary.Flags & ~MessageMarks.Flagged,
                Conversation = target.Summary.Conversation is { } conversation ? conversation with { IsFlagged = flagged } : null,
            },
            async () =>
            {
                var applied = true;
                foreach (var group in changing.GroupBy(t => AccountOf(t).Id))
                {
                    applied &= (await _actions.SetFlaggedAsync(group.Key, [.. group.SelectMany(t => flagged ? [t.Key] : t.Keys)], flagged, CancellationToken.None)).Reached;
                }

                return applied;
            });
    }

    /// <summary>
    /// Shows a change on the rows at once, then makes it. A list read started before the change is dropped (it holds
    /// the old state). When the change could not be made, a row still showing it gets its previous state back; a row
    /// changed again meanwhile (a star set while this was running) is left as it is and read again from the cache.
    /// </summary>
    private async Task ApplyOptimisticAsync(List<MessageItemViewModel> rows, Func<MessageItemViewModel, MessageSummary> change, Func<Task<bool>> apply)
    {
        if (rows.Count == 0)
        {
            return;
        }

        _listGeneration++;
        var changes = new List<(MessageItemViewModel Row, MessageSummary Before, MessageSummary Shown)>(rows.Count);
        foreach (var row in rows)
        {
            var before = row.Summary;
            row.Summary = change(row);
            changes.Add((row, before, row.Summary));
        }

        OnPropertyChanged(nameof(SelectionHasUnread));

        var applied = false;
        try
        {
            applied = await apply();
        }
        finally
        {
            if (!applied)
            {
                var changedSince = false;
                foreach (var (row, before, shown) in changes)
                {
                    _readWhileFiltered.Remove(row.Key);
                    if (ReferenceEquals(row.Summary, shown))
                    {
                        row.Summary = before;
                    }
                    else
                    {
                        changedSince = true;
                    }
                }

                if (!_disposed)
                {
                    _feedback.Notify(_localizer["action.notApplied"]);
                    if (changedSince)
                    {
                        UiTasks.Observe(LoadListAsync(keepLoaded: true, _lifetime.Token));
                    }
                }
            }
        }
    }

    // ---- The buttons of a row (shown on hover) -------------------------------------------------

    [RelayCommand]
    private Task ArchiveRowAsync(MessageItemViewModel? item) => OnRowAsync(item, ArchiveAsync);

    [RelayCommand]
    private Task DeleteRowAsync(MessageItemViewModel? item) => OnRowAsync(item, DeleteAsync);

    [RelayCommand]
    private Task ToggleReadRowAsync(MessageItemViewModel? item) => OnRowAsync(item, ToggleReadAsync);

    /// <summary>
    /// A button of a row acts on that row without opening it, unless the row is part of a larger selection: then on
    /// all of it, as the star does.
    /// </summary>
    private async Task OnRowAsync(MessageItemViewModel? item, Func<Task> action)
    {
        if (item is null)
        {
            return;
        }

        var previous = _menuTarget;
        if (!(_selection.Count > 1 && _selection.Contains(item)))
        {
            _menuTarget = item;
        }

        try
        {
            await action();
        }
        finally
        {
            if (ReferenceEquals(_menuTarget, item))
            {
                _menuTarget = previous;
            }
        }
    }

    [RelayCommand]
    private async Task ToggleReadAsync()
    {
        var targets = Targets;
        if (targets.Count > 0)
        {
            await SetReadAsync(targets, targets.Any(t => t.IsUnread));
        }
    }

    /// <summary>Marks the whole folder read (the INBOX of every account in the unified inbox), messages not downloaded included.</summary>
    [RelayCommand]
    private async Task MarkAllReadAsync()
    {
        IReadOnlyList<(AccountId Account, FolderId Folder)> folders = IsUnified
            ? [.. _unifiedInboxes.Select(i => (i.Value.Id, i.Key))]
            : SelectedFolder is { } folder ? [(Account.Id, folder.Folder.Id)] : [];
        // The rows first, then the cache; the server follows in the background.
        await ApplyOptimisticAsync(
            [.. Messages.Where(m => m.IsUnread)],
            item => item.Summary with
            {
                Flags = item.Summary.Flags | MessageMarks.Seen,
                Conversation = item.Summary.Conversation is { } conversation ? conversation with { UnreadCount = 0 } : null,
            },
            async () =>
            {
                var applied = true;
                foreach (var (account, folderId) in folders)
                {
                    applied &= (await _actions.MarkFolderReadAsync(account, folderId, CancellationToken.None)).Reached;
                }

                return applied;
            });

        await RefreshFolderCountersAsync();
    }

    /// <summary>
    /// "Mark all as read" from the menu of a folder, open or not, of this account or another: the folder is marked
    /// read up to its newest message (on the server too), and its rows shown here follow at once.
    /// </summary>
    internal async Task MarkFolderReadAsync(FolderItemViewModel folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var (account, id) = (folder.Folder.AccountId, folder.Folder.Id);
        if (!IsUnified && account == Account.Id && SelectedFolder?.Folder.Id == id)
        {
            await MarkAllReadAsync();
            return;
        }

        async Task<bool> Apply()
        {
            var result = await _actions.MarkFolderReadAsync(account, id, CancellationToken.None);
            if (result.Status == ActionStatus.FolderNotDownloaded)
            {
                // Never opened: its newest message must be known first, for the server to be told up to where.
                if (!(await Task.Run(() => _sync.SyncFolderNowAsync(account, id, null, CancellationToken.None))).Succeeded)
                {
                    // Offline or refused: the shell's pass says why; the folder stays as it was.
                    _feedback.RequestSync();
                    return false;
                }

                result = await _actions.MarkFolderReadAsync(account, id, CancellationToken.None);
            }

            return result.Reached;
        }

        var rows = Messages.Where(m => m.IsUnread && m.Owner?.Id is { } owner ? owner == account && m.Summary.FolderId == id : m.Summary.FolderId == id).ToList();
        if (rows.Count == 0)
        {
            await Apply();
        }
        else
        {
            await ApplyOptimisticAsync(
                rows,
                item => item.Summary with
                {
                    Flags = item.Summary.Flags | MessageMarks.Seen,
                    Conversation = item.Summary.Conversation is { } conversation ? conversation with { UnreadCount = 0 } : null,
                },
                Apply);
        }

        await RefreshFolderCountersAsync();
    }

    [RelayCommand]
    private Task ArchiveAsync() => RemoveAsync(
        (account, keys) => _actions.ArchiveAsync(account, keys, CancellationToken.None),
        "action.noTarget.Archive",
        new UndoText("undo.archive", account => HasFolderAsync(account, SpecialFolder.Archive)));

    /// <summary>
    /// "Send and archive": the message a reply answered goes to Archive, as the Archive button would do it
    /// (off the list with the usual undo bar when it is shown, else directly).
    /// </summary>
    public async Task ArchiveRepliedAsync(AccountId account, MessageKey key)
    {
        var undo = new UndoText("undo.archive", a => HasFolderAsync(a, SpecialFolder.Archive));
        if (Messages.FirstOrDefault(m => m.Key == key || m.Keys.Contains(key)) is { } item)
        {
            await RemoveAsync([item], (a, keys) => _actions.ArchiveAsync(a, keys, CancellationToken.None), "action.noTarget.Archive", undo);
            return;
        }

        if (!await HasFolderAsync(account, SpecialFolder.Archive))
        {
            _feedback.Notify(_localizer["action.noTarget.Archive"]);
            return;
        }

        await _actions.ArchiveAsync(account, [key], CancellationToken.None);
        await RefreshFolderCountersAsync();
    }

    /// <summary>
    /// "Report spam": the messages go to Spam and, once that is done (after the undo delay), their senders are
    /// blocked: their next messages go to Spam too.
    /// </summary>
    [RelayCommand]
    private Task SpamAsync()
    {
        var senders = Targets.Select(t => t.Summary.From?.Address).ToList();
        return RemoveAsync(
            async (account, keys) =>
            {
                var result = await _actions.MarkSpamAsync(account, keys, CancellationToken.None);
                await LearnAsync(result, senders, SenderListKind.Blocked);
                return result;
            },
            "action.noTarget.Junk",
            new UndoText("undo.spam", account => HasFolderAsync(account, SpecialFolder.Junk)));
    }

    /// <summary>"Not spam": the messages go back to the inbox and their senders are allowed (never sent to Spam again).</summary>
    [RelayCommand]
    private Task NotSpamAsync()
    {
        var senders = Targets.Select(t => t.Summary.From?.Address).ToList();
        return RemoveAsync(
            async (account, keys) =>
            {
                var result = await _actions.MarkNotSpamAsync(account, keys, CancellationToken.None);
                await LearnAsync(result, senders, SenderListKind.Allowed);
                return result;
            },
            "action.noTarget.Inbox",
            new UndoText("undo.notSpam", account => HasFolderAsync(account, SpecialFolder.Inbox)));
    }

    private async Task LearnAsync(ActionResult result, IReadOnlyList<string?> senders, SenderListKind kind)
    {
        if (result.Succeeded && _senders is not null)
        {
            await _senders.LearnAsync(senders, kind, CancellationToken.None);
        }
    }

    [RelayCommand]
    private Task MoveToAsync(FolderItemViewModel? target) => target is null
        ? Task.CompletedTask
        : MoveAsync(Targets, target);

    /// <summary>Moves messages to a folder of their account; those of another account (unified inbox) stay.</summary>
    internal async Task MoveAsync(IReadOnlyList<MessageItemViewModel> items, FolderItemViewModel target)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(target);
        var movable = items.Where(i => AccountOf(i).Id == target.Folder.AccountId && i.Summary.FolderId != target.Folder.Id).ToList();
        if (movable.Count < items.Count(i => i.Summary.FolderId != target.Folder.Id))
        {
            _feedback.Notify(_localizer["action.move.otherAccounts"]);
        }

        await RemoveAsync(
            movable,
            (account, keys) => _actions.MoveAsync(account, keys, target.Folder.Id, CancellationToken.None),
            "action.noTarget.None",
            new UndoText("undo.move", _ => Task.FromResult(true), target.Name));
    }

    /// <summary>"New folder…" of the Move lists: the folder is named and created, then the messages go there.</summary>
    public bool CanMoveToNewFolder => _feedback.CanCreateFolder;

    [RelayCommand]
    private async Task MoveToNewFolderAsync()
    {
        // The messages are taken before the dialog: what is selected behind it may change meanwhile.
        var targets = Targets;
        if (targets.Count == 0)
        {
            return;
        }

        var account = AccountOf(IsUnified && SelectedMessage is { } shown ? shown : targets[0]);
        if (await _feedback.CreateFolderAsync(account.Id) is not { } created)
        {
            return;
        }

        var target = (IsUnified ? _ownerFolders : SystemFolders.Concat(UserFolders)).FirstOrDefault(f => f.Folder.Id == created.Id)
            ?? new FolderItemViewModel(created, _localizer);
        await MoveAsync(targets, target);
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        var targets = Targets;
        if (targets.Count == 0)
        {
            return;
        }

        var permanent = new HashSet<AccountId>();
        foreach (var group in targets.GroupBy(t => AccountOf(t).Id))
        {
            if (await _actions.IsPermanentDeleteAsync(group.Key, [.. group.SelectMany(t => t.Keys)], CancellationToken.None))
            {
                permanent.Add(group.Key);
            }
        }

        if (permanent.Count > 0 && !await _feedback.ConfirmAsync(
                _localizer["action.delete.permanent.title"],
                _localizer.Plural("action.delete.permanent.message", targets.Count),
                _localizer["action.delete.permanent.confirm"],
                destructive: true))
        {
            return;
        }

        // A permanent delete was just confirmed: applied at once; a move to the Trash can be undone.
        await RemoveAsync(
            targets,
            (account, keys) => _actions.DeleteAsync(account, keys, permanent.Contains(account), CancellationToken.None),
            "action.noTarget.Trash",
            permanent.Count > 0 ? null : new UndoText("undo.trash", account => HasFolderAsync(account, SpecialFolder.Trash)));
    }

    internal Task SetReadAsync(MessageItemViewModel item, bool read) => SetReadAsync([item], read);

    private async Task SetReadAsync(IReadOnlyList<MessageItemViewModel> items, bool read)
    {
        var changing = items.Where(i => i.IsUnread == read).ToList();
        if (changing.Count == 0)
        {
            return;
        }

        if (read && UnreadOnly)
        {
            _readWhileFiltered.UnionWith(changing.Select(i => i.Key));
        }

        await ApplyOptimisticAsync(
            changing,
            item => item.Summary with
            {
                Flags = read ? item.Summary.Flags | MessageMarks.Seen : item.Summary.Flags & ~MessageMarks.Seen,
                Conversation = item.Summary.Conversation is { } conversation ? conversation with { UnreadCount = read ? 0 : 1 } : null,
            },
            async () =>
            {
                // Reading a conversation reads all of it; marking it unread marks its newest message only.
                var applied = true;
                foreach (var group in changing.GroupBy(i => AccountOf(i).Id))
                {
                    applied &= (await _actions.MarkReadAsync(group.Key, [.. group.SelectMany(i => read ? i.Keys : [i.Key])], read, CancellationToken.None)).Reached;
                }

                return applied;
            });

        if (!_disposed)
        {
            await RefreshFolderCountersAsync();
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The unified views: one special folder of every account in one list (the inbox, or Sent, Drafts or Spam).
/// </summary>
public sealed partial class MailboxViewModel
{
    // The accounts shown together, their INBOX folders and the total of their unread messages.
    private IReadOnlyList<Account> _unifiedAccounts = [];
    private Dictionary<FolderId, Account> _unifiedInboxes = [];
    private int _unifiedUnread;
    private readonly ReadOrder _unifiedReads = new();

    /// <summary>The INBOX of every account, merged by date (shown when there are several accounts).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(TitleIcon), nameof(UnreadText), nameof(MoveTargets), nameof(IsJunkShown), nameof(Subtitle))]
    [NotifyPropertyChangedFor(nameof(IsFolderDownloading), nameof(ShowsFolderLoader), nameof(ShowsFolderProgress), nameof(IsEmpty))]
    public partial bool IsUnified { get; set; }

    /// <summary>The special folder of every account that the unified view shows (the inbox, Sent, Drafts, Spam).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(TitleIcon), nameof(IsJunkShown))]
    public partial SpecialFolder UnifiedRole { get; private set; } = SpecialFolder.Inbox;

    /// <summary>The folders of the unified view, one per account (to synchronize them with the inboxes).</summary>
    public IReadOnlyDictionary<FolderId, Account> UnifiedFolders => _unifiedInboxes;

    /// <summary>Shows <paramref name="role"/> (the inbox by default) of every account in <paramref name="accounts"/>, in one list.</summary>
    public async Task ShowUnifiedAsync(IReadOnlyList<Account> accounts, CancellationToken cancellationToken, SpecialFolder role = SpecialFolder.Inbox)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        _unifiedAccounts = accounts;
        OnPropertyChanged(nameof(Subtitle));
        UnifiedRole = role;
        _searchCts?.Cancel();
        if (IsSearchActive)
        {
            SearchText = string.Empty;
            FilterUnread = FilterFlagged = FilterAttachments = FilterCurrentFolder = false;
            IsSearchActive = false;
        }

        ShowUnsent = false;
        SelectedMessage = null;
        SetSelectedFolderSilently(null);
        IsUnified = true;
        await LoadFirstPageAsync(cancellationToken);
    }

    /// <summary>Finds the folder of the unified role in each account and the total of their unread messages.</summary>
    private async Task<IReadOnlyList<FolderId>> UnifiedInboxesAsync(CancellationToken cancellationToken)
    {
        var read = _unifiedReads.Start();
        var inboxes = new Dictionary<FolderId, Account>();
        var unread = 0;
        foreach (var account in _unifiedAccounts)
        {
            if ((await _queries.GetFoldersAsync(account.Id, cancellationToken)).FirstOrDefault(f => f.Role == UnifiedRole) is { } inbox)
            {
                inboxes[inbox.Id] = account;
                unread += inbox.UnreadCount;
            }
        }

        if (_unifiedReads.Shows(read))
        {
            _unifiedInboxes = inboxes;
            _unifiedUnread = unread;
            OnPropertyChanged(nameof(UnreadText));
        }

        return [.. inboxes.Keys];
    }

    private MessageItemViewModel UnifiedItem(MessageSummary summary, DateTimeOffset now) =>
        new(summary, _localizer, now, _contactNames) { Owner = _unifiedInboxes.GetValueOrDefault(summary.FolderId) ?? Account };
}

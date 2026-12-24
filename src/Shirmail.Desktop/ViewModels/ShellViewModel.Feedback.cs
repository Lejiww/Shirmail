// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Compose;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>What the shell tells the user: notifications and their toasts, the undo bar, the status line, the notification area.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>The notification shown at the bottom left (only one at a time, the newest).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasToast))]
    public partial ToastViewModel? Toast { get; set; }

    public bool HasToast => Toast is not null;

    public void ShowToast(ToastViewModel toast)
    {
        Toast = toast;
        if (!toast.Stays)
        {
            UiTasks.Observe(HideToastLaterAsync(toast));
        }
    }

    /// <summary>The notification pressed: its action, then it goes.</summary>
    [RelayCommand]
    private void OpenToast()
    {
        if (Toast is { Open: { } open })
        {
            Toast = null;
            open();
        }
    }

    private async Task HideToastLaterAsync(ToastViewModel toast)
    {
        await Task.Delay(ToastDuration, _services.Time);
        if (ReferenceEquals(Toast, toast))
        {
            Toast = null;
        }
    }

    public static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(10);

    [RelayCommand]
    private void CloseToast() => Toast = null;

    /// <summary>The action that can be undone now, shown in a bar at the bottom of the window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUndo))]
    public partial UndoOffer? Undo { get; set; }

    public bool HasUndo => Undo is not null;

    public object? OfferUndo(string text, Action undo) => Undo = new UndoOffer(text, undo);

    public void WithdrawUndo(object? offer)
    {
        if (ReferenceEquals(Undo, offer))
        {
            Undo = null;
        }
    }

    /// <summary>
    /// The message waits in the outbox for <paramref name="delay"/>: "Undo" makes it a draft again and reopens it;
    /// otherwise it is sent when the delay is over (or at the next start if Shirmail is closed meanwhile).
    /// </summary>
    public void SendAfterDelay(OutboxItem item, Draft draft, ComposeKind kind, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(item);
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        object? offer = null;
        offer = OfferUndo(_services.Localizer["compose.sendingSoon"], () =>
        {
            settled.TrySetResult();
            WithdrawUndo(offer);
            UiTasks.Observe(UndoSendAsync(item, draft, kind));
        });
        UiTasks.Observe(SendWhenDueAsync(item, draft, delay, settled.Task, offer));
    }

    private async Task UndoSendAsync(OutboxItem item, Draft draft, ComposeKind kind)
    {
        var restored = await _services.Send.UndoAsync(item, draft, CancellationToken.None);
        if (restored is null)
        {
            Notify(_services.Localizer["compose.undo.tooLate"]);
            return;
        }

        OpenCompose(restored, kind);
        if (Mailbox is { } mailbox)
        {
            await mailbox.Unsent.RefreshAsync(CancellationToken.None);
        }
    }

    private async Task SendWhenDueAsync(OutboxItem item, Draft draft, TimeSpan delay, Task undone, object? offer)
    {
        await Task.WhenAny(Task.Delay(delay, _services.Time), undone);
        if (undone.IsCompleted)
        {
            return;
        }

        WithdrawUndo(offer);
        var delivery = await Task.Run(() => _services.OutboxProcessor.SendPendingAsync(item.AccountId, CancellationToken.None));
        ReportSent(ComposeViewModel.SentRecipients(draft), draft.Subject, delivery is { Sent: > 0, Waiting: 0, NeedsAttention: 0 });
        if (Mailbox is { } mailbox)
        {
            await mailbox.Unsent.RefreshAsync(CancellationToken.None);
            await mailbox.RefreshFromCacheAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// A message sent, or left in the Outbox: a notification at the bottom left of the window, with its
    /// recipients and subject, where it is seen whatever the main window shows.
    /// </summary>
    public void ReportSent(string recipients, string subject, bool delivered)
    {
        var localizer = _services.Localizer;
        ShowToast(new ToastViewModel(
            localizer[delivered ? "send.toast.sent" : "send.toast.queued"],
            delivered ? SentToText(localizer, recipients, _services.ContactNames) : localizer["compose.queued"],
            IsSuccess: delivered)
        {
            Caption = string.IsNullOrWhiteSpace(subject) ? localizer["message.subject.empty"] : subject.Trim(),
        });
    }

    /// <summary>"To Ada, Bob and 2 others": the first names of the recipients.</summary>
    internal static string SentToText(Localization.Localizer localizer, string recipients, ContactNames? contacts = null)
    {
        const int Shown = 2;
        var labels = Domain.Mail.ComposeRules.ParseRecipients(recipients).Addresses.Select(a => contacts.LabelOf(a)).ToList();
        if (labels.Count == 0)
        {
            return string.Empty;
        }

        var names = string.Join(localizer["text.separator.list"], labels.Take(Shown));
        return labels.Count <= Shown
            ? localizer.Format("send.toast.to", ("recipients", names))
            : localizer.Plural("send.toast.toMore", labels.Count - Shown, ("recipients", names));
    }

    public void Notify(string message)
    {
        StatusMessage = message;
        UiTasks.Observe(ClearLaterAsync(message));
    }

    private async Task ClearLaterAsync(string message)
    {
        try
        {
            await Task.Delay(NotificationDuration, _services.Time);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Offline and error banners stay until the situation changes.
        if (StatusMessage == message && IsInformation)
        {
            StatusMessage = string.Empty;
        }
    }

    /// <summary>
    /// The local data is being opened: the loading screen covers the window, and nothing in it can be used yet.
    /// Set by the application at launch.
    /// </summary>
    [ObservableProperty]
    public partial bool IsStarting { get; set; }

    /// <summary>A notification-area icon exists: closing the window can keep Shirmail running (set at startup).</summary>
    public bool TrayAvailable { get; set; }

    /// <summary>Closing the main window hides it, Shirmail keeps running behind its notification-area icon.</summary>
    public bool KeepsRunningWhenClosed => TrayAvailable && _services.Preferences.Current.CloseToTray;

    /// <summary>"Quit" was chosen: the main window really closes and the application ends.</summary>
    public bool IsQuitting { get; private set; }

    /// <summary>Raised by <see cref="QuitCommand"/>: the application closes its windows and ends.</summary>
    public event EventHandler? QuitRequested;

    [RelayCommand]
    private void Quit()
    {
        IsQuitting = true;
        QuitRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Brings the main window back (notification-area icon, its menu, a notification).</summary>
    [RelayCommand]
    private void ShowWindow() => ActivateRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The window was hidden instead of closed: the first time, say that Shirmail is still running.</summary>
    public void OnHiddenToTray()
    {
        var preferences = _services.Preferences.Current;
        if (preferences.TrayHintShown)
        {
            return;
        }

        preferences = preferences with { TrayHintShown = true };
        _services.Preferences.Current = preferences;
        if (_services.PreferencesStore is { } store)
        {
            UiTasks.Observe(store.SaveAsync(preferences, CancellationToken.None));
        }

        _services.Notifier.Show(_services.Localizer["app.name"], _services.Localizer["tray.hint"], () => ActivateRequested?.Invoke(this, EventArgs.Empty));
    }

    private NotificationPopupsViewModel? _popups;

    /// <summary>Shirmail's own notifications on screen (shown by the window layer when it has attached itself).</summary>
    public NotificationPopupsViewModel Popups => _popups ??= new NotificationPopupsViewModel(_services.Localizer, _services.Time);

    /// <summary>
    /// Shows a notification of <paramref name="kind"/>: Shirmail's own, for as long as the settings of
    /// <paramref name="account"/> say for this kind, or the system's when the user chose them (or when no window
    /// layer can show Shirmail's). Without an account, the settings of all accounts apply.
    /// </summary>
    internal void ShowNotification(NotificationKind kind, string title, string body, Action clicked, IReadOnlyList<NotificationAction>? actions = null, string? route = null, Account? account = null)
    {
        var preferences = _services.Preferences.Current.ForAccount(account);
        if (preferences.NotificationStyle == NotificationStyle.Shirmail && Popups.HasHost)
        {
            Popups.Show(kind, title, body, () =>
            {
                ActivateRequested?.Invoke(this, EventArgs.Empty);
                clicked();
            }, preferences.NotificationDuration(kind), actions);
            return;
        }

        _services.Notifier.Show(title, body, NotificationSource.Of(account), route, clicked);
    }

    /// <summary>
    /// An example of a notification of <paramref name="kind"/>, as the settings (of <paramref name="account"/>, or of
    /// all accounts) would show it: the settings' "Try" button.
    /// </summary>
    internal void ShowExampleNotification(NotificationKind kind, string title, string body, Account? account = null) => ShowNotification(kind, title, body, () => { }, account: account);

    /// <summary>
    /// <paramref name="account"/> as it is saved now: the settings change its notifications without the navigation
    /// being read again.
    /// </summary>
    private async Task<Account> AsSavedAsync(Account account, CancellationToken cancellationToken) =>
        (await _services.Accounts.ListAsync(cancellationToken)).FirstOrDefault(a => a.Id == account.Id) ?? account;

    /// <summary>An action failed in an unexpected way (reported by the application, never with details).</summary>
    public void ReportUnexpectedError() => Notify(_services.Localizer["error.unexpected"]);

    /// <summary>Shows a non-sensitive message when the local data could not be opened.</summary>
    public void ShowStartupError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Sync = SyncIndicator.Error;
        StatusMessage = _startupError = _services.Localizer.Format("startup.error", ("type", exception.GetType().Name));
    }

    private string? _startupError;

    /// <summary>The local data opened at a new attempt: the message of the failed one goes, if nothing replaced it.</summary>
    public void ClearStartupError()
    {
        if (_startupError is not null && StatusMessage == _startupError)
        {
            StatusMessage = string.Empty;
            if (Sync == SyncIndicator.Error)
            {
                Sync = SyncIndicator.Idle;
            }
        }

        _startupError = null;
    }

    /// <summary>
    /// Desktop notification for new mail. Its title is the address of the account that received it; its body says
    /// as much as the user chose (count, senders, subjects, beginning of the message: <see cref="NotificationDetail"/>).
    /// Pressing it opens the message, as a click on it in the list would (several messages: the account's inbox).
    /// </summary>
    internal async Task NotifyNewMessagesAsync(Account account, SortedSyncReport sorted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        ShowSortedByRules(account, sorted.Rules.Placements);
        // Two passes that end together: the second one finds what the first one told, and tells it no more.
        await _telling.WaitAsync(cancellationToken);
        try
        {
            var arrivals = await _services.Mail.GetArrivalsAsync(account.Id, NewMailNotification.Named, cancellationToken, sorted.Arrivals);
            if (sorted.Rules.Notices.Count == 0 && sorted.Rules.Placements.Count == 0 && arrivals.Keys.Count == 0)
            {
                return;
            }

            account = await AsSavedAsync(account, cancellationToken);
            await NotifyRuleNoticesAsync(account, sorted.Rules.Notices, cancellationToken);
            await NotifyNewMessagesAsync(account, arrivals, sorted.Rules.Placements, cancellationToken);
            // Told, seen in the window, or not wanted: only now, so that nothing is lost if Shirmail stops before.
            await _services.Mail.ForgetArrivalsAsync(arrivals.Keys, CancellationToken.None);
        }
        finally
        {
            _telling.Release();
        }
    }

    private readonly SemaphoreSlim _telling = new(1, 1);

    // Work of the shell that outlives a pass (reading the folders the rules filled): stopped when it closes.
    private readonly CancellationTokenSource _lifetime = new();

    // New messages the rules put in each folder of each account, until the user looks (the banner above the list).
    private readonly Dictionary<AccountId, Dictionary<Domain.Mail.FolderId, int>> _sortedByRules = [];

    private Dictionary<Domain.Mail.FolderId, int> SortedTally(AccountId accountId)
    {
        if (!_sortedByRules.TryGetValue(accountId, out var tally))
        {
            _sortedByRules[accountId] = tally = [];
        }

        return tally;
    }

    /// <summary>
    /// New mail the rules moved out of the inbox: counted in the banner above the list of the account, and the folders
    /// it went to are read as soon as the server has moved it, so that their counters and lists show it at once.
    /// </summary>
    private void ShowSortedByRules(Account account, IReadOnlyList<RulePlacement> placements)
    {
        if (placements.Count == 0)
        {
            return;
        }

        if (MailboxViewModel.Tally(SortedTally(account.Id), placements) && Mailbox is { IsUnified: false } mailbox && mailbox.Account.Id == account.Id)
        {
            mailbox.RefreshSortedFolders();
        }

        UiTasks.Observe(ReadSortedFoldersAsync(account.Id, [.. placements.Where(p => !p.Silenced).Select(p => p.Folder).Distinct()]));
    }

    private async Task ReadSortedFoldersAsync(AccountId accountId, IReadOnlyList<Domain.Mail.FolderId> folders)
    {
        if (folders.Count == 0)
        {
            return;
        }

        var token = _lifetime.Token;
        try
        {
            await Task.WhenAny(_services.Actions.WhenSentAsync(accountId), Task.Delay(MailboxViewModel.RevealSendWait, _services.Time, token));
            foreach (var folder in folders)
            {
                await Task.Run(() => _services.Sync.SyncFolderNowAsync(accountId, folder, null, token), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }

        if (Mailbox is { IsUnified: false } mailbox && mailbox.Account.Id == accountId)
        {
            await mailbox.ReloadFoldersAsync();
            if (mailbox.SelectedFolder is { } shown && folders.Contains(shown.Folder.Id))
            {
                await mailbox.RefreshFromCacheAsync(token);
            }
        }

        await RefreshAccountCountersAsync(token);
    }

    /// <summary>
    /// The notifications rules asked for ("Show a notification"): the user wrote them, so they show even while the
    /// window is open or when the account's new-mail notifications are off, but not when rule notifications are off.
    /// </summary>
    private async Task NotifyRuleNoticesAsync(Account account, IReadOnlyList<RuleNotice> notices, CancellationToken cancellationToken)
    {
        if (notices.Count == 0 || !_services.Preferences.Current.ForAccount(account).Notifies(NotificationKind.Rule))
        {
            return;
        }

        var inbox = (await _services.Mail.GetFoldersAsync(account.Id, cancellationToken)).FirstOrDefault(f => f.Role == Domain.Mail.SpecialFolder.Inbox);
        foreach (var notice in notices)
        {
            var target = NewMailNotification.TargetOf(notice, inbox?.Id);
            ShowNotification(NotificationKind.Rule, account.NameOrAddress, notice.Text, () => UiTasks.Observe(OpenNotifiedMailAsync(account.Id, target)), route: target.ToRoute(account.Id), account: account);
        }
    }

    private async Task NotifyNewMessagesAsync(Account account, Arrivals arrivals, IReadOnlyList<RulePlacement> placed, CancellationToken cancellationToken)
    {
        if (IsWindowActive
            || await NewMailNotification.PrepareAsync(_services.Mail, account, arrivals, placed, _services.Preferences.Current, _services.Localizer, cancellationToken, _services.ContactNames) is not { } alert)
        {
            return;
        }

        ShowNotification(NotificationKind.NewMail, alert.Title, alert.Body, () => UiTasks.Observe(OpenNotifiedMailAsync(account.Id, alert.Target)), await NewMailActionsAsync(account.Id, alert.ActsOn, cancellationToken), alert.Target.ToRoute(account.Id), account);
    }

    /// <summary>The snoozed messages that came back while the window is not in front, one notification for each account.</summary>
    private async Task NotifySnoozedAsync(SnoozeWake woken, CancellationToken cancellationToken)
    {
        if (IsWindowActive)
        {
            return;
        }

        foreach (var (accountId, keys) in woken.Messages)
        {
            if (Accounts.FirstOrDefault(a => a.Account.Id == accountId)?.Account is not { } known)
            {
                continue;
            }

            var messages = new List<Domain.Mail.MessageSummary>();
            foreach (var key in keys)
            {
                if (await _services.Mail.GetMessageAsync(key, cancellationToken) is { } message)
                {
                    messages.Add(message);
                }
            }

            var account = await AsSavedAsync(known, cancellationToken);
            if (await NewMailNotification.PrepareBackAsync(account, [.. messages.OrderByDescending(m => m.Date)], _services.Preferences.Current, _services.Localizer, cancellationToken, _services.ContactNames) is { } alert)
            {
                ShowNotification(NotificationKind.NewMail, alert.Title, alert.Body, () => UiTasks.Observe(OpenNotifiedMailAsync(accountId, alert.Target)), await NewMailActionsAsync(accountId, alert.ActsOn, cancellationToken), alert.Target.ToRoute(accountId), account);
            }
        }
    }

    /// <summary>
    /// What the notification of one new message offers without opening the window: read, archive, or to the Trash.
    /// "Archive" and "Delete" are offered when the account has the folder: nothing is deleted for good from a notification.
    /// </summary>
    private async Task<IReadOnlyList<NotificationAction>?> NewMailActionsAsync(AccountId accountId, Domain.Mail.MessageKey? message, CancellationToken cancellationToken)
    {
        if (message is not { } key)
        {
            return null;
        }

        var localizer = _services.Localizer;
        Domain.Mail.MessageKey[] keys = [key];
        var roles = (await _services.Mail.GetFoldersAsync(accountId, cancellationToken)).Select(f => f.Role).ToHashSet();
        List<NotificationAction> actions =
        [
            new(localizer["notify.action.read"], Icons.IconKind.MarkRead, () => UiTasks.Observe(ActFromNotificationAsync(accountId, () => _services.Actions.MarkReadAsync(accountId, keys, true, CancellationToken.None)))),
        ];
        if (roles.Contains(Domain.Mail.SpecialFolder.Archive))
        {
            actions.Add(new(localizer["notify.action.archive"], Icons.IconKind.Archive, () => UiTasks.Observe(ActFromNotificationAsync(accountId, () => _services.Actions.ArchiveAsync(accountId, keys, CancellationToken.None)))));
        }

        if (roles.Contains(Domain.Mail.SpecialFolder.Trash))
        {
            actions.Add(new(localizer["notify.action.delete"], Icons.IconKind.Trash, () => UiTasks.Observe(ActFromNotificationAsync(accountId, () => _services.Actions.DeleteAsync(accountId, keys, permanentConfirmed: false, CancellationToken.None)))));
        }

        return actions;
    }

    private async Task ActFromNotificationAsync(AccountId accountId, Func<Task<ActionResult>> act)
    {
        await Task.Run(act);
        if (Mailbox is { } mailbox && mailbox.Account.Id == accountId)
        {
            await mailbox.RefreshFromCacheAsync(CancellationToken.None);
        }
    }

    /// <summary>Opens <paramref name="message"/> of <paramref name="folderId"/>, as pressing its notification would.</summary>
    public Task OpenNotifiedMailAsync(AccountId accountId, Domain.Mail.FolderId? folderId, Domain.Mail.MessageKey? message) =>
        OpenNotifiedMailAsync(accountId, new NotifiedMail(folderId, message));

    /// <summary>
    /// Opens what <paramref name="route"/> names (the text kept with a notification, see <see cref="NotifiedMail.ToRoute"/>);
    /// false when the text names nothing Shirmail opens.
    /// </summary>
    public async Task<bool> OpenRouteAsync(string? route)
    {
        if (!NotifiedMail.TryParseRoute(route, out var account, out var target))
        {
            return false;
        }

        await OpenNotifiedMailAsync(account, target);
        return true;
    }

    /// <summary>
    /// What pressing a new-mail notification does: the window comes back on the mail view, on the folder the message
    /// is in now (the inbox, the folder a rule moved it to, or where it was put since), with the message selected and
    /// shown as if it had been clicked in the list. A message a rule moved appears there once the server has moved it
    /// and the folder is read. A message the list does not hold (older than what is listed, hidden by a filter) opens
    /// on its own. Whatever covered the mail (another page, a search, rows ticked) gives way.
    /// </summary>
    public async Task OpenNotifiedMailAsync(AccountId accountId, NotifiedMail target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ActivateRequested?.Invoke(this, EventArgs.Empty);
        if (Accounts.FirstOrDefault(a => a.Account.Id == accountId) is not { } item)
        {
            return;
        }

        IsCalendarShown = false;
        IsStacksShown = false;
        if (Overlay is not null)
        {
            Overlay = null;
        }

        if (DeviceTraits.IsPhone)
        {
            // On a phone a message opened on its own is a page over the list: it would hide the one asked for.
            foreach (var page in MessageWindows.ToList())
            {
                page.CloseCommand.Execute(null);
            }
        }

        if (Mailbox is { IsPicking: true } picking)
        {
            picking.StopPickingCommand.Execute(null);
        }

        // The message as it is now: it may have been moved since the notification was shown, or be gone.
        var summary = target.Key is { } wanted ? await _services.Mail.GetMessageAsync(wanted, CancellationToken.None) : null;
        if (summary is null && target is { Key: not null, KnownAs: { Length: > 0 } header })
        {
            summary = await _services.Mail.FindByMessageIdAsync(accountId, header, CancellationToken.None);
        }

        if (summary is not null && Mailbox is { } shown && shown.Messages.FirstOrDefault(m => m.Keys.Contains(summary.Key)) is { } listed)
        {
            // Already in the list on screen (its inbox, every inbox together): shown there, the list stays.
            shown.SelectedMessage = listed;
            return;
        }

        var folderId = summary?.FolderId ?? target.Folder;
        item.IsExpanded = true;
        if (Mailbox is { } current && current.Account.Id == accountId)
        {
            if (current.IsSearchActive)
            {
                await current.ClearSearchCommand.ExecuteAsync(null);
            }

            current.ShowUnsent = false;
            // Every inbox together has no folder of its own: choosing the folder also leaves that view.
            if (folderId is { } id && current.SystemFolders.Concat(current.UserFolders).FirstOrDefault(f => f.Folder.Id == id) is { } folder
                && !ReferenceEquals(current.SelectedFolder, folder))
            {
                current.SelectedFolder = folder;
            }

            await current.WhenListLoadedAsync();
        }
        else
        {
            await ShowAccountAsync(item.Account, CancellationToken.None, folderId);
            if (Mailbox is { } opened)
            {
                await opened.WhenListLoadedAsync();
            }
        }

        if (summary is not null && Mailbox is { } mailbox)
        {
            if (mailbox.Messages.FirstOrDefault(m => m.Keys.Contains(summary.Key)) is not { } row)
            {
                await mailbox.RefreshFromCacheAsync(CancellationToken.None);
                row = mailbox.Messages.FirstOrDefault(m => m.Keys.Contains(summary.Key));
            }

            if (row is not null)
            {
                mailbox.SelectedMessage = row;
            }
            else
            {
                OpenMessageWindow(new MessageItemViewModel(summary, _services.Localizer, _services.Time.GetUtcNow(), _services.ContactNames));
            }
        }
        else if (target is { Key: null, MessageId: { } messageId, Folder: { } moved } && Mailbox is { } sorted && sorted.Account.Id == accountId)
        {
            await sorted.RevealMovedMessageAsync(moved, messageId, CancellationToken.None);
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Compose;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Messages written and read in their own windows, and the drafts sent later.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Message editors open in their own windows (several at once); the view creates one window per item.</summary>
    public ObservableCollection<ComposeWindowViewModel> ComposeWindows { get; } = [];

    /// <summary>Messages opened in their own windows; the view creates one window per item.</summary>
    public ObservableCollection<MessageWindowViewModel> MessageWindows { get; } = [];

    /// <summary>The settings in their own window, on a computer (at most one; on a phone they open over the page).</summary>
    public ObservableCollection<SettingsViewModel> SettingsWindows { get; } = [];

    /// <summary>The settings open now, in their window or over the page.</summary>
    public SettingsViewModel? OpenedSettings => SettingsWindows.FirstOrDefault() ?? Overlay as SettingsViewModel;

    /// <summary>How often scheduled drafts ("Send later") are checked while Shirmail is open.</summary>
    public static readonly TimeSpan ScheduledCheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// "Send later": sends, for every account, the scheduled drafts whose time has come. A draft open in an
    /// editor waits until the editor is closed.
    /// </summary>
    public async Task SendScheduledAsync(CancellationToken cancellationToken)
    {
        // The shell's own schedule and a wake-up of the system can ask at the same moment: a message leaves once.
        await _scheduledPass.WaitAsync(cancellationToken);
        try
        {
            await SendDueScheduledAsync(cancellationToken);
        }
        finally
        {
            _scheduledPass.Release();
        }
    }

    private readonly SemaphoreSlim _scheduledPass = new(1, 1);

    private async Task SendDueScheduledAsync(CancellationToken cancellationToken)
    {
        var open = ComposeWindows.Select(w => w.DraftId).Where(id => id.Value != 0).ToHashSet();
        var sent = 0;
        var refused = new List<DraftId>();
        foreach (var accountId in Accounts.Select(a => a.Account.Id).ToList())
        {
            sent += await Task.Run(() => _services.Send.SendDueScheduledAsync(accountId, open, cancellationToken, refused), cancellationToken);
        }

        // A scheduled message that could not leave (it can no longer be signed or encrypted, a recipient is wrong)
        // is never sent another way: it waits in the drafts, and the user is told.
        if (refused.Count > 0)
        {
            Notify(_services.Localizer.Plural("compose.scheduledRefused", refused.Count));
        }

        if (sent == 0)
        {
            if (refused.Count > 0 && Mailbox is { } drafts)
            {
                await drafts.RefreshFromCacheAsync(cancellationToken);
            }

            return;
        }

        Notify(_services.Localizer.Plural("compose.scheduledSent", sent));
        if (Mailbox is { } mailbox)
        {
            await mailbox.Unsent.RefreshAsync(cancellationToken);
            await mailbox.RefreshFromCacheAsync(cancellationToken);
        }
    }
    public void RequestSync()
    {
        if (SyncNowCommand.IsRunning)
        {
            // A pass is ending (its list and counters refresh): one more pass follows it, never lost.
            if (!_syncRequestedAgain)
            {
                _syncRequestedAgain = true;
                UiTasks.Observe(SyncAfterCurrentAsync());
            }

            return;
        }

        if (SyncNowCommand.CanExecute(null))
        {
            UiTasks.Observe(SyncNowCommand.ExecuteAsync(null));
        }
    }

    private bool _syncRequestedAgain;

    private async Task SyncAfterCurrentAsync()
    {
        try
        {
            if (SyncNowCommand.ExecutionTask is { } running)
            {
                await running.ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _syncRequestedAgain = false;
        }

        RequestSync();
    }

    public void OpenCompose(Draft draft, ComposeKind kind)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (Mailbox is not { } mailbox)
        {
            return;
        }

        if (!draft.IsNew && ComposeWindows.FirstOrDefault(w => w.DraftId == draft.Id) is { } open)
        {
            open.RequestActivate();
            return;
        }

        var host = new ComposeWindowViewModel(this, _services.Localizer) { DraftId = draft.Id };
        // The draft's own account (a reply from the unified inbox goes out from the account that received the message).
        var account = Accounts.FirstOrDefault(a => a.Account.Id == draft.AccountId)?.Account ?? mailbox.Account;
        var compose = new ComposeViewModel(account, draft, kind, _services.Composer, _services.Send, _services.Files, host, _services.Localizer, _services.HtmlEditor, _services.Recipients, _services.Contacts)
        {
            UndoSendDelay = TimeSpan.FromSeconds(_services.Preferences.Current.UndoSendSeconds),
            Shortcuts = Shortcuts,
            Senders = [.. Accounts.Select(a => new SenderOption(a.Account))],
            // The answered message belongs to the account that received it, whatever the sender chosen afterwards.
            ArchiveReplied = key => Mailbox is { } shown ? shown.ArchiveRepliedAsync(draft.AccountId, key) : Task.CompletedTask,
            Templates = _services.Templates,
            ShowPage = host.ShowPage,
            ChooseSendTime = current => host.ChooseSendTimeAsync(_services.Time.GetLocalNow().DateTime, current, _services.Time.LocalTimeZone),
            SmimeKeys = _services.SmimeKeys,
            SmimeProtector = _services.SmimeProtector,
        };
        UiTasks.Observe(compose.InitializeSmimeAsync());
        host.Compose = compose;
        compose.Closed += (_, outcome) =>
        {
            ComposeWindows.Remove(host);
            UiTasks.Observe(AfterComposeAsync(outcome));
        };
        ComposeWindows.Add(host);
    }

    [RelayCommand]
    private void OpenMessageWindow(MessageItemViewModel? item)
    {
        if (item is null || Mailbox is not { } mailbox)
        {
            return;
        }

        if (MessageWindows.FirstOrDefault(w => w.Key == item.Key) is { } open)
        {
            open.RequestActivate();
            return;
        }

        // The mailbox is looked up at each action: the account shown may change while the window stays open.
        var window = new MessageWindowViewModel(mailbox, () => Mailbox, item, mailbox.CreateReading()) { Shortcuts = Shortcuts };
        window.CloseRequested += (_, _) =>
        {
            MessageWindows.Remove(window);
            window.Dispose();
        };
        MessageWindows.Add(window);
        UiTasks.Observe(window.LoadAsync());
    }

    /// <summary>An editor closed: the mailbox shown then (not the one of the time it opened) shows what changed.</summary>
    private async Task AfterComposeAsync(ComposeOutcome outcome)
    {
        if (Mailbox is not { } mailbox)
        {
            return;
        }

        await mailbox.Unsent.RefreshAsync(CancellationToken.None);
        if (outcome is ComposeOutcome.Sent or ComposeOutcome.Queued)
        {
            await mailbox.RefreshFromCacheAsync(CancellationToken.None);
        }
    }
}

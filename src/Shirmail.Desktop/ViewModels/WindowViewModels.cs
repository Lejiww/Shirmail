// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Compose;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// One message editor in its own window, so several messages can be written at once while the
/// mailbox stays usable. Confirmations raised by the editor appear over the editor itself.
/// </summary>
public sealed partial class ComposeWindowViewModel : ObservableObject, IShellFeedback
{
    private readonly IShellFeedback _shell;
    private readonly Localizer _localizer;
    private ComposeViewModel? _compose;

    public ComposeWindowViewModel(IShellFeedback shell, Localizer localizer)
    {
        _shell = shell;
        _localizer = localizer;
    }

    /// <summary>Asks the view to bring the window to the front (the same draft was opened again).</summary>
    public event EventHandler? ActivateRequested;

    public ComposeViewModel Compose
    {
        get => _compose ?? throw new InvalidOperationException("The editor is not attached yet.");
        internal set => _compose = value;
    }

    /// <summary>Draft shown by this window, to avoid opening the same draft twice.</summary>
    internal DraftId DraftId { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverlay))]
    public partial ConfirmViewModel? Overlay { get; set; }

    public bool HasOverlay => Overlay is not null;

    /// <summary>A larger dialog over the editor ("Send later"); confirmations keep <see cref="Overlay"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialog))]
    public partial object? Dialog { get; set; }

    public bool HasDialog => Dialog is not null;

    /// <summary>Shows a page over the editor (the Templates page); it goes away when it asks to close.</summary>
    public void ShowPage(TemplatesViewModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        page.CloseRequested += (_, _) => Dialog = null;
        Dialog = page;
    }

    /// <summary>Opens "Send later" over the editor; the chosen time (UTC), or null when cancelled.</summary>
    public async Task<DateTimeOffset?> ChooseSendTimeAsync(DateTime localNow, DateTimeOffset? current, TimeZoneInfo? zone = null)
    {
        // A dialog still open is answered with its safe choice first: nothing waits for an answer forever.
        (Dialog as IOverlayQuestion)?.RequestClose();
        var dialog = new ScheduleSendViewModel(_localizer, localNow, current, zone: zone);
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(Dialog, dialog))
            {
                Dialog = null;
            }
        };
        Dialog = dialog;
        return await dialog.Answer;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmLabel, bool destructive)
    {
        // A confirmation still open is cancelled first: nothing waits for an answer forever.
        Overlay?.Complete(false);
        var dialog = new ConfirmViewModel(title, message, confirmLabel, _localizer["action.cancel"], destructive);
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(Overlay, dialog))
            {
                Overlay = null;
            }
        };
        Overlay = dialog;
        return await dialog.Answer;
    }

    /// <summary>Short messages ("sent", "draft saved") go to the main window, which stays open.</summary>
    public void Notify(string message) => _shell.Notify(message);

    /// <summary>The editor's window closes once the message is sent: the main window says what became of it.</summary>
    public void ReportSent(string recipients, string subject, bool delivered) => _shell.ReportSent(recipients, subject, delivered);

    public void OpenCompose(Draft draft, ComposeKind kind) => _shell.OpenCompose(draft, kind);

    public void SendAfterDelay(OutboxItem item, Draft draft, ComposeKind kind, TimeSpan delay) => _shell.SendAfterDelay(item, draft, kind, delay);

    /// <summary>The editor's window has no undo banner: nothing is offered there.</summary>
    public object? OfferUndo(string text, Action undo) => null;

    public void WithdrawUndo(object? offer)
    {
        // Nothing was offered (see OfferUndo).
    }

    /// <summary>The editor's window shows no folder: there is nothing to synchronize from it.</summary>
    public void RequestSync()
    {
    }

    /// <summary>The editor's window shows no folder: nothing is downloaded ahead from it.</summary>
    public void RequestPrefetch(Domain.Accounts.AccountId accountId, FolderId folderId)
    {
    }

    /// <summary>The editor's window lists no folder to move to.</summary>
    public bool CanCreateFolder => false;

    public Task<MailFolder?> CreateFolderAsync(Domain.Accounts.AccountId accountId) => Task.FromResult<MailFolder?>(null);

    internal void RequestActivate() => ActivateRequested?.Invoke(this, EventArgs.Empty);
}

/// <summary>A message opened in its own window (double-click in the list): content, attachments and replies.</summary>
public sealed partial class MessageWindowViewModel : ObservableObject, IDisposable
{
    private readonly MailboxViewModel _origin;
    private readonly Func<MailboxViewModel?> _current;
    private readonly CancellationTokenSource _loading = new();

    /// <param name="origin">The mailbox the message was opened from (its account answers and forwards it).</param>
    /// <param name="current">The mailbox shown now, which gets the changes when it shows the same message's list.</param>
    public MessageWindowViewModel(MailboxViewModel origin, Func<MailboxViewModel?> current, MessageItemViewModel message, ReadingViewModel reading)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(current);
        _origin = origin;
        _current = current;
        Message = message;
        Reading = reading;
    }

    /// <summary>The shortcuts in force (those of the message window answer here).</summary>
    public Shortcuts.ShortcutService? Shortcuts { get; init; }

    /// <summary>
    /// The mailbox to act through: the one shown now when it lists the same account the same way, else the one the
    /// message was opened from (which knows its account, even once it is no longer shown).
    /// </summary>
    private MailboxViewModel Mailbox =>
        _current() is { } shown && shown.IsUnified == _origin.IsUnified && shown.Account.Id == _origin.Account.Id ? shown : _origin;

    public event EventHandler? CloseRequested;

    /// <summary>Asks the view to bring the window to the front (the same message was opened again).</summary>
    public event EventHandler? ActivateRequested;

    public MessageItemViewModel Message { get; }

    public ReadingViewModel Reading { get; }

    public MessageKey Key => Message.Key;

    public string Title => Message.Subject;

    internal async Task LoadAsync()
    {
        await Reading.ShowAsync(Message, _loading.Token);
        if (Message.IsUnread)
        {
            var mailbox = Mailbox;
            await mailbox.SetReadAsync(mailbox.Messages.FirstOrDefault(m => m.Key == Message.Key) ?? Message, true);
        }
    }

    internal void RequestActivate() => ActivateRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private Task ReplyAsync() => Mailbox.StartReplyAsync(Message, Reading, replyAll: false);

    [RelayCommand]
    private Task ReplyAllAsync() => Mailbox.StartReplyAsync(Message, Reading, replyAll: true);

    [RelayCommand]
    private Task ForwardAsync() => Mailbox.ForwardAsync(Message, Reading);

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    private bool _disposed;

    /// <summary>Releases the page once: the shell and the view that shows it may both ask for it when it closes.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _loading.Cancel();
        _loading.Dispose();
        Reading.Dispose();
    }
}

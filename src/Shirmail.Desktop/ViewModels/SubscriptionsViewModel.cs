// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A mailing list of the account, in the left column: checked to act on several at once.</summary>
public sealed partial class SubscriptionRowViewModel : ObservableObject
{
    public SubscriptionRowViewModel(Subscription subscription, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(localizer);
        Subscription = subscription;
        var sender = subscription.Sender;
        Title = string.IsNullOrWhiteSpace(sender.Name) ? sender.Address : sender.Name;
        Detail = localizer.Format(
            "subscriptions.sender.detail",
            ("count", localizer.Plural("cleanup.messages", sender.Count)),
            ("date", sender.Last.ToLocalTime().ToString("d", localizer.Culture)));
        WayText = localizer[$"subscriptions.way.{subscription.Options.Best}"];
        AccessibleName = DisplayText.List(localizer, Title, Detail, WayText);
    }

    public Subscription Subscription { get; }

    public string Title { get; }

    public string Address => Subscription.Sender.Address;

    public bool ShowsAddress => !string.Equals(Title, Address, StringComparison.Ordinal);

    public string Detail { get; }

    /// <summary>How it is left: one click, an email, a web page.</summary>
    public string WayText { get; }

    public bool CanUnsubscribe => Subscription.Options.Best != UnsubscribeWay.None && !IsUnsubscribed && !IsUnsubscribeQueued;

    public bool CanDelete => !IsDeleted && !IsDeleteQueued;

    /// <summary>Waiting in the background queue (to leave, or to trash its messages).</summary>
    public bool IsQueued => IsUnsubscribeQueued || IsDeleteQueued;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUnsubscribe), nameof(IsQueued))]
    public partial bool IsUnsubscribeQueued { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDelete), nameof(IsQueued))]
    public partial bool IsDeleteQueued { get; set; }

    /// <summary>A click on the row: checks or unchecks it.</summary>
    [RelayCommand]
    private void Toggle() => IsChecked = !IsChecked;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUnsubscribe))]
    public partial bool IsUnsubscribed { get; set; }

    /// <summary>Its messages went to the Trash.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    public partial bool IsDeleted { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    public string AccessibleName { get; }
}

/// <summary>A message of the list selected, in the right column.</summary>
public sealed class SubscriptionMessageViewModel(FolderDigest item, Localizer localizer)
{
    public FolderDigest Item { get; } = item;

    public string Subject { get; } = string.IsNullOrWhiteSpace(item.Digest.Subject) ? localizer["message.subject.empty"] : item.Digest.Subject;

    public string DateText { get; } = item.Digest.Date.ToLocalTime().ToString("g", localizer.Culture);

    public bool IsUnread { get; } = !item.Digest.Flags.HasFlag(MessageMarks.Seen);

    public string AccessibleName => DisplayText.List(localizer, Subject, DateText);
}

/// <summary>
/// "Manage subscriptions" of one account: the mailing lists found on the server (messages with a List-Unsubscribe
/// header), their messages and a look at each one (plain text, nothing loaded from the network), then leaving one
/// or several lists and, if asked, sending all their messages to the Trash. Nothing is sent or deleted before the
/// user said what to do, with the ways spelled out (request, email from the account, web page).
/// </summary>
public sealed partial class SubscriptionsViewModel : ObservableObject, IDisposable, IOverlayPage
{
    // Escape steps back: the question, then the message shown, then the window.
    void IOverlayPage.RequestClose() => Back();

    private readonly MailboxCleanup _cleanup;
    private readonly UnsubscribeWorker? _queue;
    private readonly IShellFeedback _feedback;
    private readonly Localizer _localizer;
    private CancellationTokenSource? _work;
    private CancellationTokenSource? _preview;

    public SubscriptionsViewModel(MailboxCleanup cleanup, UnsubscribeWorker? queue, IShellFeedback feedback, Localizer localizer, Account account)
    {
        _cleanup = cleanup;
        _queue = queue;
        _feedback = feedback;
        _localizer = localizer;
        Account = account;
        Subtitle = localizer.Format("subscriptions.subtitle", ("account", account.EmailAddress));
    }

    public event EventHandler? CloseRequested;

    /// <summary>A web page to open in the browser, already chosen by the user (an unsubscribe page).</summary>
    public event EventHandler<Uri>? OpenWebRequested;

    public Account Account { get; }

    public string Subtitle { get; }

    // ---- Search on the server ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasSenders))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string LoadingText { get; set; } = string.Empty;

    /// <summary>Share of the messages read (0 to 1), for the progress bar.</summary>
    [ObservableProperty]
    public partial double LoadingRatio { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsEmpty), nameof(HasSenders))]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    public bool IsEmpty => !IsLoading && !HasError && Senders.Count == 0;

    public bool HasSenders => !IsLoading && Senders.Count > 0;

    public ObservableCollection<SubscriptionRowViewModel> Senders { get; } = [];

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        _work?.Cancel();
        _work?.Dispose();
        var work = _work = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = work.Token;
        Senders.Clear();
        _checkedCount = 0;
        SelectedSender = null;
        ErrorText = string.Empty;
        ResultText = string.Empty;
        LoadingRatio = 0;
        LoadingText = _localizer["subscriptions.loading"];
        IsLoading = true;
        try
        {
            var progress = new Progress<AnalysisProgress>(p =>
            {
                LoadingRatio = p.Total == 0 ? 0 : (double)p.Read / p.Total;
                LoadingText = _localizer.Format("subscriptions.loading.progress", ("read", p.Read.ToString("N0", _localizer.Culture)), ("total", p.Total.ToString("N0", _localizer.Culture)));
            });
            var (status, found) = await Task.Run(() => _cleanup.FindSubscriptionsAsync(Account.Id, progress, token), token);
            if (!ReferenceEquals(_work, work))
            {
                // A newer load (Retry) shows its own result.
                return;
            }

            if (found is null)
            {
                ErrorText = _localizer[$"cleanup.failed.{status}"];
                return;
            }

            foreach (var subscription in found)
            {
                var row = new SubscriptionRowViewModel(subscription, _localizer);
                row.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(SubscriptionRowViewModel.IsChecked))
                    {
                        _checkedCount += row.IsChecked ? 1 : -1;
                        OnCheckedChanged();
                    }
                };
                Senders.Add(row);
            }

            SelectedSender = Senders.FirstOrDefault();
            if (_queue is not null)
            {
                foreach (var job in await _queue.PendingAsync(token))
                {
                    OnJobChanged(job);
                }
            }
        }
        catch (OperationCanceledException) when (ReferenceEquals(_work, work))
        {
            ErrorText = _localizer["cleanup.cancelled"];
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer load.
        }
        finally
        {
            if (ReferenceEquals(_work, work))
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(HasSenders));
                OnCheckedChanged();
            }
        }
    }

    [RelayCommand]
    private Task RetryAsync() => LoadAsync(CancellationToken.None);

    // ---- Selection: the list shown on the right, the lists checked for an action ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedSender))]
    public partial SubscriptionRowViewModel? SelectedSender { get; set; }

    public bool HasSelectedSender => SelectedSender is not null;

    public ObservableCollection<SubscriptionMessageViewModel> Messages { get; } = [];

    partial void OnSelectedSenderChanged(SubscriptionRowViewModel? value)
    {
        SelectedMessage = null;
        Messages.Clear();
        foreach (var message in value is { IsDeleted: false } ? value.Subscription.Messages : [])
        {
            Messages.Add(new SubscriptionMessageViewModel(message, _localizer));
        }

        MessagesTitle = value is null ? string.Empty : _localizer.Format("subscriptions.messages.title", ("sender", value.Title), ("count", _localizer.Plural("cleanup.messages", value.Subscription.Messages.Count)));
        OnPropertyChanged(nameof(HasNoMessages));
        NotifyTargets();
    }

    /// <summary>The list selected has nothing left here: its messages went to the Trash.</summary>
    public bool HasNoMessages => SelectedSender is not null && Messages.Count == 0;

    [ObservableProperty]
    public partial string MessagesTitle { get; set; } = string.Empty;

    // Kept up to date by each row as it is checked or unchecked: no count over the whole list at every click.
    private int _checkedCount;

    public int CheckedCount => _checkedCount;

    public bool AllChecked
    {
        get => Senders.Count > 0 && _checkedCount == Senders.Count;
        set
        {
            foreach (var row in Senders)
            {
                row.IsChecked = value;
            }
        }
    }

    private void OnCheckedChanged()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(AllChecked));
        NotifyTargets();
    }

    /// <summary>What the buttons act on: the lists checked, else the one selected.</summary>
    private IReadOnlyList<SubscriptionRowViewModel> Targets() => CheckedCount > 0
        ? [.. Senders.Where(s => s.IsChecked)]
        : SelectedSender is { } one ? [one] : [];

    public string TargetText => CheckedCount switch
    {
        0 => SelectedSender?.Title ?? string.Empty,
        1 => Senders.First(s => s.IsChecked).Title,
        var several => _localizer.Plural("subscriptions.selected", several),
    };

    private void NotifyTargets()
    {
        OnPropertyChanged(nameof(TargetText));
        UnsubscribeCommand.NotifyCanExecuteChanged();
        DeleteMessagesCommand.NotifyCanExecuteChanged();
    }

    // ---- Looking at a message (plain text, read from the server, nothing kept or loaded from the network) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewOpen))]
    public partial SubscriptionMessageViewModel? SelectedMessage { get; set; }

    public bool IsPreviewOpen => SelectedMessage is not null;

    [ObservableProperty]
    public partial bool IsPreviewLoading { get; set; }

    [ObservableProperty]
    public partial string PreviewText { get; set; } = string.Empty;

    partial void OnSelectedMessageChanged(SubscriptionMessageViewModel? value)
    {
        _preview?.Cancel();
        _preview?.Dispose();
        _preview = null;
        PreviewText = string.Empty;
        if (value is not null)
        {
            _preview = new CancellationTokenSource();
            UiTasks.Observe(LoadPreviewAsync(value, _preview.Token));
        }
    }

    private async Task LoadPreviewAsync(SubscriptionMessageViewModel message, CancellationToken cancellationToken)
    {
        IsPreviewLoading = true;
        try
        {
            var (status, content) = await Task.Run(() => _cleanup.ReadAsync(Account.Id, message.Item, cancellationToken), cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            PreviewText = content is not null
                ? (string.IsNullOrWhiteSpace(content.PlainText) ? _localizer["subscriptions.preview.empty"] : content.PlainText.Trim())
                : status == SyncStatus.Success ? _localizer["subscriptions.preview.gone"] : _localizer[$"cleanup.failed.{status}"];
        }
        catch (OperationCanceledException)
        {
            // Another message was chosen, or the window closed.
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsPreviewLoading = false;
            }
        }
    }

    [RelayCommand]
    private void ClosePreview() => SelectedMessage = null;

    // ---- What to do: asked first, in the window, then queued in the background (the window stays free) ----

    [ObservableProperty]
    public partial string ResultText { get; set; } = string.Empty;

    /// <summary>The question "what do you want to do?" is shown.</summary>
    [ObservableProperty]
    public partial bool IsAsking { get; set; }

    /// <summary>Also send every message of these lists to the Trash.</summary>
    [ObservableProperty]
    public partial bool AlsoDelete { get; set; }

    [ObservableProperty]
    public partial string AskTitle { get; set; } = string.Empty;

    /// <summary>The ways, spelled out: requests, emails sent from the account, pages opened in the browser.</summary>
    public ObservableCollection<string> AskLines { get; } = [];

    [ObservableProperty]
    public partial string AlsoDeleteText { get; set; } = string.Empty;

    private IReadOnlyList<SubscriptionRowViewModel> _asked = [];

    private readonly HashSet<long> _over = [];

    private bool CanUnsubscribe() => !IsLoading && _queue is not null && Targets().Any(t => t.CanUnsubscribe);

    private bool CanDelete() => !IsLoading && _queue is not null && Targets().Any(t => t.CanDelete);

    [RelayCommand(CanExecute = nameof(CanUnsubscribe))]
    private void Unsubscribe()
    {
        _asked = [.. Targets().Where(t => t.CanUnsubscribe)];
        if (_asked.Count == 0)
        {
            return;
        }

        AskTitle = _asked.Count == 1
            ? _localizer.Format("subscriptions.ask.title.one", ("sender", _asked[0].Title))
            : _localizer.Plural("subscriptions.ask.title", _asked.Count);
        AskLines.Clear();
        AddLine(UnsubscribeWay.OneClick, "subscriptions.ask.oneClick");
        AddLine(UnsubscribeWay.Mail, "subscriptions.ask.mail");
        AddLine(UnsubscribeWay.Web, "subscriptions.ask.web");
        AskLines.Add(_localizer["subscriptions.ask.background"]);
        AlsoDeleteText = _localizer.Format("subscriptions.ask.delete", ("count", _localizer.Plural("cleanup.messages", _asked.Sum(a => a.Subscription.Messages.Count))));
        AlsoDelete = false;
        IsAsking = true;

        void AddLine(UnsubscribeWay way, string key)
        {
            var count = _asked.Count(a => a.Subscription.Options.Best == way);
            if (count > 0)
            {
                AskLines.Add(_localizer.Format(key, ("count", _localizer.Plural("subscriptions.lists", count)), ("account", Account.EmailAddress)));
            }
        }
    }

    [RelayCommand]
    private void CancelAsk()
    {
        IsAsking = false;
        _asked = [];
    }

    /// <summary>
    /// Queues the lists asked about (one click, email), opens the web pages at once (they need the browser), and
    /// queues the Trash moves when chosen. Returns as soon as it is written down: the queue works in the background.
    /// </summary>
    [RelayCommand]
    private async Task ConfirmUnsubscribeAsync()
    {
        var rows = _asked;
        var delete = AlsoDelete;
        IsAsking = false;
        _asked = [];
        if (rows.Count == 0 || _queue is null)
        {
            return;
        }

        foreach (var row in rows.Where(r => r.Subscription.Options is { Best: UnsubscribeWay.Web, Web: not null }))
        {
            OpenWebRequested?.Invoke(this, row.Subscription.Options.Web!);
            row.IsUnsubscribed = true;
            row.StatusText = _localizer["subscriptions.status.Web"];
        }

        await EnqueueAsync([.. rows.Select(r => new UnsubscribeRequest(r.Subscription, r.Title, Unsubscribe: true, Delete: delete && r.CanDelete))]);
    }

    /// <summary>Queues every message of the lists for the Trash, after a confirmation that gives their number.</summary>
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteMessagesAsync()
    {
        var rows = Targets().Where(t => t.CanDelete).ToList();
        var count = rows.Sum(r => r.Subscription.Messages.Count);
        if (count == 0 || _queue is null)
        {
            return;
        }

        var what = rows.Count == 1 ? rows[0].Title : _localizer.Plural("subscriptions.lists", rows.Count);
        if (!await _feedback.ConfirmAsync(
                _localizer["cleanup.confirm.title.Trash"],
                _localizer.Format("cleanup.confirm.Trash", ("count", _localizer.Plural("cleanup.messages", count)), ("what", what)),
                _localizer["cleanup.confirm.button.Trash"],
                destructive: true))
        {
            return;
        }

        await EnqueueAsync([.. rows.Select(r => new UnsubscribeRequest(r.Subscription, r.Title, Unsubscribe: false, Delete: true))]);
    }

    private async Task EnqueueAsync(IReadOnlyList<UnsubscribeRequest> requests)
    {
        var jobs = await _queue!.EnqueueAsync(Account.Id, requests, _localizer["cleanup.unsubscribe.subject"], CancellationToken.None);
        foreach (var job in jobs)
        {
            OnJobChanged(job);
        }

        foreach (var row in Senders.Where(r => r.IsChecked))
        {
            row.IsChecked = false;
        }

        if (jobs.Count > 0)
        {
            ResultText = _localizer.Plural("subscriptions.queued", jobs.Count);
        }

        NotifyTargets();
    }

    /// <summary>A job moved on in the background: its row says where it stands.</summary>
    public void OnJobChanged(UnsubscribeJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.AccountId != Account.Id || Senders.FirstOrDefault(r => string.Equals(r.Address, job.Sender, StringComparison.OrdinalIgnoreCase)) is not { } row)
        {
            return;
        }

        // The queue may report a job over before the window hears it was added: never step back.
        if (!job.IsOver && _over.Contains(job.Id))
        {
            return;
        }

        if (job.IsOver)
        {
            _over.Add(job.Id);
        }

        row.IsUnsubscribeQueued = job.Unsubscribe == QueueStep.Pending;
        row.IsDeleteQueued = job.Delete == QueueStep.Pending;
        row.IsUnsubscribed |= job.Unsubscribe == QueueStep.Done;
        if (job.Delete == QueueStep.Done && !row.IsDeleted)
        {
            row.IsDeleted = true;
            if (ReferenceEquals(SelectedSender, row))
            {
                SelectedMessage = null;
                Messages.Clear();
                OnPropertyChanged(nameof(HasNoMessages));
            }
        }

        row.StatusText = StatusOf(job, row);
        NotifyTargets();
    }

    private string StatusOf(UnsubscribeJob job, SubscriptionRowViewModel row)
    {
        if (job.Unsubscribe == QueueStep.Failed || job.Delete == QueueStep.Failed)
        {
            return _localizer["subscriptions.status.failed"];
        }

        if (!job.IsOver)
        {
            // Pending jobs show the queue badge; only retries get a status text.
            return job.Attempts > 0 ? _localizer["subscriptions.status.retrying"] : string.Empty;
        }

        var parts = new List<string>();
        if (job.Unsubscribe == QueueStep.Done)
        {
            parts.Add(_localizer[$"subscriptions.status.{row.Subscription.Options.Best}"]);
        }

        if (job.Delete == QueueStep.Done)
        {
            parts.Add(_localizer.Plural("cleanup.done.Trash", job.Trashed));
        }

        return DisplayText.Sentences(_localizer, parts);
    }

    /// <summary>A batch is over while the window is open: its summary is shown here (no notification).</summary>
    public void OnBatchCompleted(UnsubscribeBatchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        foreach (var job in result.Jobs)
        {
            OnJobChanged(job);
        }

        ResultText = Toast(result, _localizer, null).Message;
    }

    /// <summary>The notification of a batch over: what was left, what went to the Trash, what failed.</summary>
    public static ToastViewModel Toast(UnsubscribeBatchResult result, Localizer localizer, string? account)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(localizer);
        var parts = new List<string>();
        if (result.Left > 0)
        {
            parts.Add(localizer.Plural("subscriptions.result.left", result.Left));
        }

        if (result.Trashed > 0)
        {
            parts.Add(localizer.Plural("cleanup.done.Trash", result.Trashed));
        }

        if (result.Failed > 0)
        {
            parts.Add(localizer.Plural("subscriptions.result.failed", result.Failed));
        }

        return new ToastViewModel(localizer["subscriptions.toast.title"], DisplayText.Sentences(localizer, parts), result.Failed == 0) { Caption = account };
    }

    /// <summary>Escape: closes the question, then the message shown, then the window.</summary>
    [RelayCommand]
    private void Back()
    {
        if (IsAsking)
        {
            CancelAsk();
        }
        else if (IsPreviewOpen)
        {
            SelectedMessage = null;
        }
        else
        {
            Close();
        }
    }

    [RelayCommand]
    private void Close()
    {
        // The queue goes on: only the search and the message being read stop.
        _work?.Cancel();
        _preview?.Cancel();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _work?.Cancel();
        _work?.Dispose();
        _work = null;
        _preview?.Cancel();
        _preview?.Dispose();
        _preview = null;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Calendar;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The calendar page of the shell: switching between Mail and Calendar, and its dialogs.</summary>
public sealed partial class ShellViewModel : ICalendarHost
{
    /// <summary>The calendar page, created the first time it is shown (null when the calendar is not available).</summary>
    [ObservableProperty]
    public partial CalendarViewModel? CalendarPage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMailShown), nameof(IsMailWithAccounts), nameof(IsMailMode))]
    public partial bool IsCalendarShown { get; set; }

    /// <summary>The message list and reading pane are shown (neither the calendar nor the Stacks page).</summary>
    public bool IsMailShown => !IsCalendarShown && !IsStacksShown;

    /// <summary>The mail side of the window: its navigation, with the mail view or the Stacks page.</summary>
    public bool IsMailMode => !IsCalendarShown;

    /// <summary>Mail is shown and there is an account to act on (search, write a message).</summary>
    public bool IsMailWithAccounts => IsMailShown && HasAccounts;

    public bool HasCalendar => _services.Calendar is not null;

    [RelayCommand]
    private void ShowMail()
    {
        IsCalendarShown = false;
        IsStacksShown = false;
    }

    [RelayCommand]
    private async Task ShowCalendarAsync()
    {
        if (_services.Calendar is not { } calendar)
        {
            return;
        }

        CalendarPage ??= new CalendarViewModel(calendar, this, _services.Localizer, _services.Time, CalendarZone);
        CalendarPage.SetAccounts([.. Accounts.Select(a => a.Account)]);
        IsStacksShown = false;
        IsCalendarShown = true;
        await CalendarPage.LoadAsync(CancellationToken.None);
        UiTasks.Observe(SyncCalendarsAsync(CancellationToken.None));
    }

    /// <summary>
    /// How often the calendars are synchronized with their servers in the background. While nothing listens
    /// (<see cref="Application.Mail.MailPace"/>), they are synchronized with each check of the mail instead.
    /// </summary>
    public static readonly TimeSpan CalendarSyncInterval = TimeSpan.FromMinutes(5);

    /// <summary>A change made here goes to the server this long after the last one (several changes, one pass).</summary>
    public static readonly TimeSpan CalendarChangeDelay = TimeSpan.FromSeconds(3);

    private DateTimeOffset _lastCalendarSync = DateTimeOffset.MinValue;

    // With a check of the mail, a little less than its interval is enough: the last synchronization ended after that check began.
    private bool IsCalendarSyncDue =>
        _services.Time.GetUtcNow() - _lastCalendarSync >= (_services.Pace.Listens ? CalendarSyncInterval : CheckInterval * MinCheckSpacing);

    /// <summary>
    /// Synchronizes the calendars when their time has come; <paramref name="withMail"/>: the mail has just been checked,
    /// and the network is in use already. While nothing listens, they wait for that moment.
    /// </summary>
    internal Task SyncCalendarsIfDueAsync(bool withMail, CancellationToken cancellationToken) =>
        IsCalendarSyncDue && (withMail || _services.Pace.Listens)
            ? RunPassAsync("calendar", () => SyncCalendarsAsync(cancellationToken), cancellationToken)
            : Task.CompletedTask;

    private bool _calendarSyncScheduled;
    private readonly HashSet<Domain.Accounts.AccountId> _calendarProblemsShown = [];

    // The calendar pass running, if any: a second request waits for it instead of running beside it.
    private Task? _calendarSync;

    /// <summary>
    /// Synchronizes the calendars of every account with their servers. A refused password is said
    /// once per account and session; a change that lost a conflict with the server is said too. One pass at a
    /// time: a request made while one runs joins it.
    /// </summary>
    public Task SyncCalendarsAsync(CancellationToken cancellationToken)
    {
        if (_calendarSync is { IsCompleted: false } running)
        {
            return running;
        }

        _calendarSync = SyncCalendarsOnceAsync(cancellationToken);
        return _calendarSync;
    }

    private async Task SyncCalendarsOnceAsync(CancellationToken cancellationToken)
    {
        if (_services.Calendar?.Sync is not { } sync)
        {
            return;
        }

        _lastCalendarSync = _services.Time.GetUtcNow();
        var conflicts = 0;
        CalendarPage?.IsSyncing = true;
        try
        {
            await SyncEachCalendarAsync(sync, c => conflicts += c, cancellationToken);
        }
        finally
        {
            CalendarPage?.IsSyncing = false;
        }

        if (conflicts > 0)
        {
            ShowToast(new ToastViewModel(_services.Localizer["nav.calendar"], _services.Localizer.Plural("calendar.sync.conflict", conflicts), IsSuccess: false));
        }

        if (CalendarPage is { } page)
        {
            page.SetAccounts([.. Accounts.Select(a => a.Account)]);
            await page.LoadAsync(cancellationToken);
        }
    }

    // Each account in turn; the page shows each account's events as soon as they are saved, not at the end.
    private async Task SyncEachCalendarAsync(Application.Calendar.CalendarSync sync, Action<int> conflicts, CancellationToken cancellationToken)
    {
        foreach (var account in Accounts.Select(a => a.Account).ToList())
        {
            var report = await sync.SyncAsync(account, cancellationToken);
            conflicts(report.Conflicts);
            if (CalendarPage is { } shown)
            {
                await shown.RefreshAsync(cancellationToken);
            }

            if (report.Problem == CalendarServerProblem.Unauthorized && _calendarProblemsShown.Add(account.Id))
            {
                // OAuth accounts without the calendar scope must sign in again to grant it.
                var key = account.OAuthProvider is null ? "calendar.sync.unauthorized" : "calendar.sync.reconnect";
                ShowToast(new ToastViewModel(_services.Localizer["nav.calendar"], _services.Localizer.Format(key, ("account", account.Label)), IsSuccess: false));
            }
        }
    }

    // A change made here: sent to its server shortly after (several quick changes, one pass).
    private void OnCalendarEventsChanged(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_calendarSyncScheduled || _services.Calendar?.Sync is null)
        {
            return;
        }

        _calendarSyncScheduled = true;
        UiTasks.Observe(SyncSoonAsync());
    });

    private async Task SyncSoonAsync()
    {
        await Task.Delay(CalendarChangeDelay, _services.Time);
        _calendarSyncScheduled = false;
        await SyncCalendarsAsync(CancellationToken.None);
    }

    [RelayCommand]
    private Task NewEventAsync() => CalendarPage?.NewEventCommand.ExecuteAsync(null) ?? Task.CompletedTask;

    public Task<EditScope?> AskScopeAsync(bool deleting)
    {
        var dialog = new SeriesScopeViewModel(_services.Localizer, deleting);
        return AskAsync(dialog, h => dialog.Closed += h, dialog.Answer);
    }

    public Task<NotifyChoice> AskNotifyAsync(string title, string message, bool canSendDirectly)
    {
        var dialog = new NotifyPeopleViewModel(_services.Localizer, title, message, canSendDirectly);
        return AskAsync(dialog, h => dialog.Closed += h, dialog.Answer);
    }

    public void OpenCompose(Application.Compose.Draft draft) => OpenCompose(draft, draft.InReplyTo is null ? ComposeKind.New : ComposeKind.Reply);

    public Task<IReadOnlyList<PickedFile>> PickFilesAsync(string title) => _services.Files.PickFilesAsync(title, CancellationToken.None);

    public Task<Stream?> SaveFileAsync(string title, string suggestedName, SaveFileType type) => _services.Files.SaveFileAsync(title, suggestedName, type, CancellationToken.None);

    public async Task OpenLinkAsync(string address)
    {
        if (await LinkApproval.ApproveAsync(this, _services.Localizer, address) is { } page)
        {
            OpenWebRequested?.Invoke(this, page);
        }
    }

    public async Task ShowEditorAsync(EventEditorViewModel editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        var previous = Overlay;
        editor.CloseRequested += (_, _) =>
        {
            if (ReferenceEquals(Overlay, editor))
            {
                ShowAgain(previous);
            }
        };
        Overlay = editor;
        await editor.Closed;
    }

    /// <summary>How often the reminders are checked.</summary>
    public static readonly TimeSpan ReminderInterval = TimeSpan.FromSeconds(30);

    private CancellationTokenSource? _reminders;

    /// <summary>Checks the reminders now, then every <see cref="ReminderInterval"/>, until the shell is disposed.</summary>
    private void StartReminders()
    {
        if (_services.Calendar is not { } calendar || _reminders is not null)
        {
            return;
        }

        calendar.Events.Changed += OnCalendarEventsChanged;

        _reminders = new CancellationTokenSource();
        var token = _reminders.Token;
        UiTasks.Observe(Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    // Each pass on its own: a failed check or synchronization never stops the reminders.
                    await RunPassAsync("reminders", () => CheckRemindersAsync(token), token);
                    await SyncCalendarsIfDueAsync(withMail: false, token);
                    await Task.Delay(ReminderInterval, _services.Time, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Window closed.
            }
        }, CancellationToken.None));
    }

    /// <summary>Shows the reminders due since the last check: in the window, and as a system notification.</summary>
    public async Task CheckRemindersAsync(CancellationToken cancellationToken)
    {
        if (_services.Calendar?.Reminders is not { } reminders)
        {
            return;
        }

        foreach (var due in await reminders.CheckAsync(cancellationToken))
        {
            ShowReminder(due);
        }
    }

    private void ShowReminder(DueReminder due)
    {
        var localizer = _services.Localizer;
        var item = due.Occurrence.Event;
        var title = string.IsNullOrWhiteSpace(item.Title) ? localizer["calendar.noTitle"] : item.Title;
        var when = ReminderWhen(due.Occurrence);
        var message = string.IsNullOrWhiteSpace(item.Location) ? when : localizer.Format("calendar.reminder.withLocation", ("when", when), ("location", item.Location));
        // Pressed, the reminder opens the event in its window, with the mail that brought it; it stays until then.
        ShowToast(new ToastViewModel(title, message, IsSuccess: true)
        {
            Caption = localizer["calendar.reminder.title"],
            Open = () => UiTasks.Observe(OpenEventAsync(due.Occurrence)),
            OpenLabel = localizer["calendar.reminder.open"],
            Stays = true,
        });

        UiTasks.Observe(NotifyReminderAsync(due, title, when));
    }

    // Titled by the address of the account the calendar belongs to; shown and as detailed as the settings of that
    // account say (a calendar of this computer only: the settings of all accounts).
    private async Task NotifyReminderAsync(DueReminder due, string title, string when)
    {
        var item = due.Occurrence.Event;
        Account? account = null;
        if (_services.Calendar is { } calendar)
        {
            var owner = (await calendar.Queries.ListCalendarsAsync(CancellationToken.None)).FirstOrDefault(c => c.Id == item.CalendarId)?.AccountId;
            account = Accounts.FirstOrDefault(a => a.Account.Id == owner)?.Account is { } known ? await AsSavedAsync(known, CancellationToken.None) : null;
        }

        var preferences = _services.Preferences.Current.ForAccount(account);
        if (!preferences.Notifies(NotificationKind.Reminder))
        {
            return;
        }

        var (heading, body) = ReminderNotification.Compose(account?.NameOrAddress, title, when, item.Location, item.Description, preferences.ReminderDetail, _services.Localizer);
        ShowNotification(NotificationKind.Reminder, heading, body, () => UiTasks.Observe(OpenEventAsync(due.Occurrence)), account: account);
    }

    /// <summary>Asks the main window to come to the front (a system notification was pressed).</summary>
    public event EventHandler? ActivateRequested;

    /// <summary>Events opened in their own window (from a reminder).</summary>
    public System.Collections.ObjectModel.ObservableCollection<EventWindowViewModel> EventWindows { get; } = [];

    private readonly HashSet<(string Uid, DateTimeOffset Start)> _eventsOpening = [];

    /// <summary>The time zone the calendar shows, everywhere in the shell.</summary>
    internal TimeZoneInfo CalendarZone => _services.CalendarZone ?? _services.Time.LocalTimeZone;

    /// <summary>
    /// Opens an event in its own window: its details, then the mail that brought it (found on this computer by the
    /// event's UID), shown as in the reading pane. The same event opened again brings its window to the front.
    /// </summary>
    public async Task OpenEventAsync(Domain.Calendar.EventOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        if (_services.Calendar is not { } calendar)
        {
            return;
        }

        if (Toast?.Open is not null)
        {
            Toast = null;
        }

        if (EventWindows.FirstOrDefault(w => w.Occurrence.Event.Uid == occurrence.Event.Uid && w.Occurrence.Start == occurrence.Start) is { } open)
        {
            open.RequestActivate();
            return;
        }

        // Pressed twice while its calendar is read: one window only.
        var opening = (occurrence.Event.Uid, occurrence.Start);
        if (!_eventsOpening.Add(opening))
        {
            return;
        }

        EventWindowViewModel window;
        try
        {
            var calendars = await calendar.Queries.ListCalendarsAsync(CancellationToken.None);
            var info = calendars.FirstOrDefault(c => c.Id == occurrence.Event.CalendarId);
            var account = info?.AccountId is { } id ? Accounts.FirstOrDefault(a => a.Account.Id == id)?.Account : null;
            var calendarText = info is null ? string.Empty
                : account is null ? (string.IsNullOrWhiteSpace(info.Name) ? _services.Localizer["calendar.local.name"] : info.Name)
                : string.IsNullOrWhiteSpace(info.Name) || info.Name.Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase) ? account.EmailAddress
                : DisplayText.Dotted(_services.Localizer, account.EmailAddress, info.Name);
            var colorKey = $"Brush.Avatar.{Math.Abs(info?.Color ?? 0) % DisplayFormat.AvatarPaletteSize}";
            window = new EventWindowViewModel(occurrence, calendarText, colorKey, _services.Localizer, CalendarZone, () => ShowInCalendarAsync(occurrence), OpenLinkAsync);
            window.CloseRequested += (_, _) =>
            {
                EventWindows.Remove(window);
                window.Dispose();
            };
            EventWindows.Add(window);
        }
        finally
        {
            _eventsOpening.Remove(opening);
        }

        // The mail that brought it, read with the mailbox of its account (any account in the unified inbox).
        MessageItemViewModel? message = null;
        if (calendar.Meetings is { } meetings && Mailbox is { } mailbox && await meetings.FindOriginalAsync(occurrence.Event, CancellationToken.None) is { } found)
        {
            message = new MessageItemViewModel(found.Message, _services.Localizer, _services.Time.GetUtcNow(), _services.ContactNames)
            {
                Owner = Accounts.FirstOrDefault(a => a.Account.Id == found.Account)?.Account,
            };
            await window.ShowMailAsync(mailbox, message, mailbox.CreateReading());
            return;
        }

        await window.ShowMailAsync(null, null, null);
    }

    /// <summary>The calendar shown on the event's day, the event selected.</summary>
    private async Task ShowInCalendarAsync(Domain.Calendar.EventOccurrence occurrence)
    {
        ActivateRequested?.Invoke(this, EventArgs.Empty);
        await ShowCalendarAsync();
        if (CalendarPage is { } page)
        {
            await page.ShowOccurrenceAsync(occurrence);
        }
    }

    private string ReminderWhen(Domain.Calendar.EventOccurrence occurrence)
    {
        var localizer = _services.Localizer;
        var zone = CalendarZone;
        var now = TimeZoneInfo.ConvertTime(_services.Time.GetUtcNow(), zone);
        if (occurrence.Event.IsAllDay)
        {
            var date = DateOnly.FromDateTime(occurrence.Start.UtcDateTime);
            return date == DateOnly.FromDateTime(now.DateTime) ? localizer["calendar.reminder.todayAllDay"]
                : localizer.Format("calendar.reminder.dateAllDay", ("date", date.ToString("D", localizer.Culture)));
        }

        var start = TimeZoneInfo.ConvertTime(occurrence.Start, zone);
        var time = start.ToString("t", localizer.Culture);
        if (start <= now)
        {
            return localizer.Format("calendar.reminder.started", ("time", time));
        }

        return start.Date == now.Date ? localizer.Format("calendar.reminder.today", ("time", time))
            : start.Date == now.Date.AddDays(1) ? localizer.Format("calendar.reminder.tomorrow", ("time", time))
            : localizer.Format("calendar.reminder.date", ("date", start.ToString("D", localizer.Culture)), ("time", time));
    }

    private void DisposeCalendar()
    {
        if (_services.Calendar is { } calendar)
        {
            calendar.Events.Changed -= OnCalendarEventsChanged;
        }

        _reminders?.Cancel();
        _reminders?.Dispose();
        _reminders = null;
        CalendarPage?.Dispose();
        StacksPage?.Dispose();
        foreach (var settings in SettingsWindows.ToList())
        {
            settings.Dispose();
        }
    }
}

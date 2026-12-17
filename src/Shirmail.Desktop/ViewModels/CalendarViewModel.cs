// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Calendar;
using Shirmail.Application.Compose;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>Use cases the calendar needs, grouped to keep constructors readable.</summary>
public sealed record CalendarServices(CalendarQueries Queries, ManageEvents Events, CalendarSetup Setup)
{
    /// <summary>Reminders (none when not provided: no reminder is shown).</summary>
    public EventReminders? Reminders { get; init; }

    /// <summary>Meetings by e-mail (none when not provided: participants are kept, nobody is written to).</summary>
    public MeetingInvitations? Meetings { get; init; }

    /// <summary>Synchronization with the calendar servers (none when not provided: calendars stay on this computer).</summary>
    public CalendarSync? Sync { get; init; }

    /// <summary>People offered when inviting (none when not provided: addresses are typed in full).</summary>
    public Application.Compose.RecipientSuggestions? Recipients { get; init; }

    /// <summary>.ics files in and out (none when not provided: the menu entries are hidden).</summary>
    public CalendarFiles? Files { get; init; }
}

/// <summary>What the calendar asks of the window: dialogs and the undo bar.</summary>
public interface ICalendarHost
{
    /// <summary>For a date of a series: change this date only, or the whole series (null: cancelled).</summary>
    Task<EditScope?> AskScopeAsync(bool deleting);

    /// <summary>Shows the event editor until it is closed.</summary>
    Task ShowEditorAsync(EventEditorViewModel editor);

    /// <summary>Offers to undo what was just done, for a few seconds.</summary>
    object? OfferUndo(string text, Action undo);

    /// <summary>
    /// Asks whether to tell the people of an event: for a new meeting, send its invitation, write a message first or
    /// not; for a change, write to them (the message editor opens) or not.
    /// </summary>
    Task<NotifyChoice> AskNotifyAsync(string title, string message, bool canSendDirectly);

    /// <summary>Opens the message editor on a message ready to send (the calendar part attached).</summary>
    void OpenCompose(Application.Compose.Draft draft);

    /// <summary>Shows a short, non-blocking message.</summary>
    void Notify(string message);

    /// <summary>Opens a link written in an event (its place or notes) once the user has seen its address and agreed.</summary>
    Task OpenLinkAsync(string address);

    /// <summary>Asks for files to open (their content); empty when cancelled.</summary>
    Task<IReadOnlyList<Services.PickedFile>> PickFilesAsync(string title);

    /// <summary>Asks where to save a file of one type; null when cancelled.</summary>
    Task<Stream?> SaveFileAsync(string title, string suggestedName, Services.SaveFileType type);
}

/// <summary>
/// The calendar page: day, work week, week and month views of the visible calendars, navigation, the
/// calendars list, and every change of an event (create, edit, move, resize, delete) with undo.
/// </summary>
public sealed partial class CalendarViewModel : ObservableObject, IDisposable
{
    private readonly CalendarServices _services;
    private readonly ICalendarHost _host;
    private readonly Localizer _localizer;
    private readonly TimeProvider _time;
    private readonly TimeZoneInfo _zone;
    private readonly DayOfWeek _firstDayOfWeek;
    private IReadOnlyList<CalendarInfo> _calendars = [];
    private IReadOnlyList<Account> _accounts = [];
    private CancellationTokenSource? _loading;

    public CalendarViewModel(CalendarServices services, ICalendarHost host, Localizer localizer, TimeProvider time, TimeZoneInfo? zone = null, DayOfWeek? firstDayOfWeek = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _host = host;
        _localizer = localizer;
        _time = time;
        _zone = zone ?? TimeZoneInfo.Local;
        _firstDayOfWeek = firstDayOfWeek ?? CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        Anchor = Today;
        Hours = HourLabels(localizer.Culture);
        _services.Events.Changed += OnEventsChanged;
        _localizer.PropertyChanged += OnLanguageChanged;
    }

    /// <summary>Labels of the hour ruler, midnight to 11 PM.</summary>
    public IReadOnlyList<string> Hours { get; private set; }

    private static IReadOnlyList<string> HourLabels(CultureInfo culture) =>
        [.. Enumerable.Range(0, 24).Select(h => new DateTime(2000, 1, 1, h, 0, 0, DateTimeKind.Unspecified).ToString("t", culture))];

    public ObservableCollection<CalendarDayViewModel> Days { get; } = [];

    /// <summary>Month view: six weeks of seven days.</summary>
    public ObservableCollection<CalendarWeekViewModel> Weeks { get; } = [];

    /// <summary>Month view: the names of the days of the week, in order.</summary>
    public ObservableCollection<string> WeekdayNames { get; } = [];

    public ObservableCollection<CalendarItemViewModel> Calendars { get; } = [];

    public MiniMonthViewModel MiniMonth { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMonth), nameof(IsTimeGrid), nameof(IsDay), nameof(IsWorkWeek), nameof(IsWeek), nameof(ShowsTimeGrid), nameof(ShowsWeekList))]
    public partial CalendarPeriod Mode { get; set; } = CalendarPeriod.Week;

    [ObservableProperty]
    public partial DateOnly Anchor { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    /// <summary>Minutes since midnight now, for the line that marks the current time.</summary>
    [ObservableProperty]
    public partial int NowMinutes { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial CalendarEventBlockViewModel? Selected { get; set; }

    [ObservableProperty]
    public partial bool HasAllDayEvents { get; set; }

    public bool HasSelection => Selected is not null;

    public bool IsMonth => Mode == CalendarPeriod.Month;

    public bool IsTimeGrid => Mode != CalendarPeriod.Month;

    public bool IsDay => Mode == CalendarPeriod.Day;

    public bool IsWorkWeek => Mode == CalendarPeriod.WorkWeek;

    public bool IsWeek => Mode == CalendarPeriod.Week;

    /// <summary>The week as a list of days, one under the other (a narrow screen), instead of seven columns.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTimeGrid), nameof(ShowsWeekList))]
    public partial bool ListsWeek { get; set; }

    public bool ShowsWeekList => IsWeek && ListsWeek;

    public bool ShowsTimeGrid => IsTimeGrid && !ShowsWeekList;

    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _zone).DateTime);

    /// <summary>The calendars are being read on their servers (a thin bar runs under the toolbar).</summary>
    [ObservableProperty]
    public partial bool IsSyncing { get; set; }

    /// <summary>Accounts known to the shell: names of their calendars, and organizer of their meetings.</summary>
    public void SetAccounts(IReadOnlyList<Account> accounts) => _accounts = accounts;

    /// <summary>Creates the missing calendars, then shows the period around the anchor.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        _calendars = await _services.Setup.EnsureAsync(_accounts, cancellationToken);
        ListMerge.Apply(Calendars, [.. _calendars.Select(c => Item(c))], c => c.Calendar.Id, c => c.Calendar.Id, c => c, (_, _) => false);
        await RefreshAsync(cancellationToken);
    }

    /// <summary>Reads the occurrences of the period shown and lays them out.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        _loading?.Cancel();
        _loading?.Dispose();
        var loading = _loading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var (first, count) = CalendarLayout.Range(Mode, Anchor, _firstDayOfWeek);
        // A day wider on each side: whole-day events are stored in UTC dates.
        var from = CalendarLayout.At(first.AddDays(-1), 0, _zone);
        var to = CalendarLayout.At(first.AddDays(count + 1), 0, _zone);
        IReadOnlyList<EventOccurrence> occurrences;
        try
        {
            occurrences = await _services.Queries.OccurrencesAsync(from, to, loading.Token);
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return; // a newer refresh replaced this one
        }

        if (loading.IsCancellationRequested)
        {
            return; // a newer refresh replaced this one while reading
        }

        Build(first, count, occurrences);
    }

    private void Build(DateOnly first, int count, IReadOnlyList<EventOccurrence> occurrences)
    {
        var today = Today;
        _occurrences = occurrences;
        var now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _zone);
        NowMinutes = (int)now.TimeOfDay.TotalMinutes;
        var selectedKey = _pendingSelection is { } pending ? $"{pending.Id.Value}|{pending.Start.UtcTicks}" : Selected?.Key;
        _pendingSelection = null;
        Selected = null;
        Title = TitleFor(first, count);

        // What each calendar shows on its events, worked out once for the whole period.
        _shownCalendars = _calendars.ToDictionary(c => c.Id, c => (Info: c, Item: Item(c)));
        MiniMonth.Show(Anchor, today, _firstDayOfWeek, _localizer.Culture,
            first, Mode == CalendarPeriod.Month ? first.AddDays(-1) : first.AddDays(count - 1)); // the month view highlights nothing

        Days.Clear();
        Weeks.Clear();
        WeekdayNames.Clear();
        if (Mode == CalendarPeriod.Month)
        {
            KeepSelectedDateInMonth(today);
            for (var i = 0; i < 7; i++)
            {
                WeekdayNames.Add(_localizer.Culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)(((int)_firstDayOfWeek + i) % 7)));
            }

            for (var week = 0; week < 6; week++)
            {
                var row = new CalendarWeekViewModel();
                for (var d = 0; d < 7; d++)
                {
                    var date = first.AddDays(week * 7 + d);
                    var cell = new CalendarDayViewModel(date, date == today, date.Month != Anchor.Month, DayHeader(date, true));
                    FillMonthCell(cell, occurrences, selectedKey);
                    row.Days.Add(cell);
                }

                Weeks.Add(row);
            }

            ShowSelectedDay();
            return;
        }

        var anyAllDay = false;
        for (var i = 0; i < count; i++)
        {
            var date = first.AddDays(i);
            var day = new CalendarDayViewModel(date, date == today, false, DayHeader(date, false))
            {
                NowMinutes = NowMinutes,
                Weekday = date.ToString("ddd", _localizer.Culture),
                IsPast = date < today,
            };
            FillDay(day, i, occurrences, selectedKey);
            anyAllDay |= day.AllDay.Count > 0;
            Days.Add(day);
        }

        HasAllDayEvents = anyAllDay;
    }

    private void FillDay(CalendarDayViewModel day, int index, IReadOnlyList<EventOccurrence> occurrences, string? selectedKey)
    {
        var dayStart = CalendarLayout.At(day.Date, 0, _zone);
        var dayEnd = CalendarLayout.At(day.Date.AddDays(1), 0, _zone);
        var timed = new List<(EventOccurrence Occurrence, int Start, int End)>();
        foreach (var occurrence in occurrences)
        {
            if (IsWholeDay(occurrence))
            {
                if (OnDate(occurrence, day.Date))
                {
                    day.AllDay.Add(Block(occurrence, day.Date, index, 0, CalendarLayout.MinutesPerDay, selectedKey));
                }

                continue;
            }

            if (occurrence.Start < dayEnd && occurrence.End > dayStart)
            {
                // Wall-clock minutes: right on the days the clocks change (23 or 25 hours long).
                var start = occurrence.Start <= dayStart ? 0 : LocalParts(occurrence.Start).Minutes;
                var end = occurrence.End >= dayEnd ? CalendarLayout.MinutesPerDay : LocalParts(occurrence.End).Minutes;
                timed.Add((occurrence, start, Math.Max(end, start + 1)));
            }
        }

        var columns = CalendarLayout.Arrange([.. timed.Select(t => (t.Start, t.End))]);
        for (var i = 0; i < timed.Count; i++)
        {
            var block = Block(timed[i].Occurrence, day.Date, index, timed[i].Start, timed[i].End, selectedKey);
            block.Column = columns[i].Column;
            block.Columns = columns[i].Columns;
            day.Events.Add(block);
        }
    }

    private void FillMonthCell(CalendarDayViewModel cell, IReadOnlyList<EventOccurrence> occurrences, string? selectedKey)
    {
        var dayStart = CalendarLayout.At(cell.Date, 0, _zone);
        var dayEnd = CalendarLayout.At(cell.Date.AddDays(1), 0, _zone);
        var items = occurrences.Where(o => IsWholeDay(o) ? OnDate(o, cell.Date) : o.Start < dayEnd && o.End > dayStart)
            .OrderBy(o => IsWholeDay(o) ? 0 : 1).ThenBy(o => o.Start).ToList();
        FillLoad(cell, items);
        // Three events fit; a fourth turns the third line into "2 more".
        var shown = items.Count > CalendarDayViewModel.MonthVisibleEvents ? CalendarDayViewModel.MonthVisibleEvents - 1 : items.Count;
        foreach (var occurrence in items.Take(shown))
        {
            cell.Events.Add(Block(occurrence, cell.Date, 0, 0, 0, selectedKey));
        }

        cell.MoreCount = items.Count - shown;
        cell.MoreText = cell.MoreCount > 0 ? _localizer.Plural("calendar.more", cell.MoreCount) : string.Empty;
    }

    // The calendars of the period being laid out, by id, with their row (name, owner): read once per Build.
    private Dictionary<CalendarId, (CalendarInfo Info, CalendarItemViewModel Item)> _shownCalendars = [];

    private CalendarEventBlockViewModel Block(EventOccurrence occurrence, DateOnly date, int dayIndex, int start, int end, string? selectedKey)
    {
        var (calendar, item) = _shownCalendars.TryGetValue(occurrence.Event.CalendarId, out var shown) ? shown : (null, null);
        var color = Math.Abs(calendar?.Color ?? 0) % DisplayFormat.AvatarPaletteSize;
        var title = string.IsNullOrWhiteSpace(occurrence.Event.Title) ? _localizer["calendar.noTitle"] : occurrence.Event.Title;
        var time = IsWholeDay(occurrence) ? _localizer["calendar.allDay"] : TimeRange(occurrence);
        var owner = item?.Label ?? string.Empty;
        var block = new CalendarEventBlockViewModel(occurrence, date, dayIndex, title, time, $"Brush.Avatar.{color}", $"Brush.Event.{color}.Fill")
        {
            CalendarText = owner,
            OwnerInitial = item is null || item.Owner.Length == 0 ? string.Empty : DisplayFormat.Initial(item.Owner, _localizer.Culture),
            Details = string.Join("\n", new[] { title, time, occurrence.Event.Location, owner }.Where(t => !string.IsNullOrWhiteSpace(t))),
            StartMinute = start,
            EndMinute = end,
            IsReadOnly = calendar is not { IsReadOnly: false },
            AccessibleName = _localizer.Format("calendar.event.accessible", ("title", title), ("time", time), ("date", date.ToString("D", _localizer.Culture)), ("calendar", owner)),
            ShortTime = IsWholeDay(occurrence) ? string.Empty : LocalTime(occurrence.Start).ToString("t", _localizer.Culture),
        };
        if (block.Key == selectedKey)
        {
            block.IsSelected = true;
            Selected = block;
        }

        return block;
    }

    /// <summary>The instant of a local date and time of the calendar's time zone.</summary>
    public DateTimeOffset At(DateOnly date, int minutes) => CalendarLayout.At(date, minutes, _zone);

    /// <summary>Local date and minutes since midnight of an instant.</summary>
    public (DateOnly Date, int Minutes) LocalParts(DateTimeOffset instant)
    {
        var local = LocalTime(instant);
        return (DateOnly.FromDateTime(local.DateTime), (int)local.TimeOfDay.TotalMinutes);
    }

    /// <summary>The times shown in the ghost while an event is dragged.</summary>
    public string GhostText(DateTimeOffset start, DateTimeOffset end) => _localizer.Format(
        "calendar.time.range",
        ("start", LocalTime(start).ToString("t", _localizer.Culture)),
        ("end", LocalTime(end).ToString("t", _localizer.Culture)));

    private static bool IsWholeDay(EventOccurrence occurrence) => occurrence.Event.IsAllDay;

    private static bool OnDate(EventOccurrence occurrence, DateOnly date)
    {
        var first = DateOnly.FromDateTime(occurrence.Start.UtcDateTime);
        var last = DateOnly.FromDateTime(occurrence.End.UtcDateTime).AddDays(-1);
        return date >= first && date <= (last < first ? first : last);
    }

    private DateTimeOffset LocalTime(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, _zone);

    private string TimeRange(EventOccurrence occurrence) => _localizer.Format(
        "calendar.time.range",
        ("start", LocalTime(occurrence.Start).ToString("t", _localizer.Culture)),
        ("end", LocalTime(occurrence.End).ToString("t", _localizer.Culture)));

    private string DayHeader(DateOnly date, bool month) => month
        ? date.Day.ToString(_localizer.Culture)
        : _localizer.Format("calendar.day.header", ("weekday", date.ToString("ddd", _localizer.Culture)), ("day", date.Day.ToString(_localizer.Culture)));

    private string TitleFor(DateOnly first, int count)
    {
        var culture = _localizer.Culture;
        if (Mode == CalendarPeriod.Month)
        {
            return Anchor.ToString(culture.DateTimeFormat.YearMonthPattern, culture);
        }

        if (Mode == CalendarPeriod.Day)
        {
            return Anchor.ToString("D", culture);
        }

        var last = first.AddDays(count - 1);
        return first.Month == last.Month
            ? first.ToString(culture.DateTimeFormat.YearMonthPattern, culture)
            : _localizer.Format("calendar.title.twoMonths", ("first", first.ToString("MMM", culture)), ("last", last.ToString(culture.DateTimeFormat.YearMonthPattern, culture)));
    }

    /// <summary>
    /// A calendar as listed: the address of the account it belongs to, and its own name below when it has one
    /// (a calendar kept on this computer says so). A calendar without account is "On this computer".
    /// </summary>
    internal CalendarItemViewModel Item(CalendarInfo calendar)
    {
        var local = _localizer["calendar.local.name"];
        var account = calendar.AccountId is { } id ? _accounts.FirstOrDefault(a => a.Id == id) : null;
        string owner, subtitle;
        if (account is not null)
        {
            owner = account.EmailAddress;
            subtitle = !string.IsNullOrWhiteSpace(calendar.Name) && !calendar.Name.Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase) ? calendar.Name
                : calendar.IsRemote ? string.Empty : local;
        }
        else if (string.IsNullOrWhiteSpace(calendar.Name))
        {
            (owner, subtitle) = (local, string.Empty);
        }
        else
        {
            (owner, subtitle) = (calendar.Name, local);
        }

        var label = subtitle.Length > 0 ? DisplayText.Dotted(_localizer, owner, subtitle) : owner;
        return new CalendarItemViewModel(calendar, owner, subtitle, label, this);
    }

    private string CalendarName(CalendarInfo calendar) =>
        string.IsNullOrWhiteSpace(calendar.Name) ? _localizer["calendar.local.name"] : calendar.Name;

    [RelayCommand]
    private Task GoTodayAsync()
    {
        Anchor = Today;
        SelectedDate = Today;
        return RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private Task PreviousAsync()
    {
        Anchor = CalendarLayout.Step(Mode, Anchor, -1);
        return RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private Task NextAsync()
    {
        Anchor = CalendarLayout.Step(Mode, Anchor, 1);
        return RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private Task ShowModeAsync(CalendarPeriod mode)
    {
        Mode = mode;
        return RefreshAsync(CancellationToken.None);
    }

    /// <summary>Shows one day (a date of the mini month, or "+2 more" in the month view).</summary>
    [RelayCommand]
    private Task GoToDateAsync(DateOnly date)
    {
        Anchor = date;
        return RefreshAsync(CancellationToken.None);
    }

    /// <summary>Shows the day of an occurrence, the occurrence selected (an event opened from its window).</summary>
    public Task ShowOccurrenceAsync(EventOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        Anchor = DateOnly.FromDateTime(LocalTime(occurrence.Start).DateTime);
        _pendingSelection = (occurrence.Event.Id, occurrence.Start);
        return RefreshAsync(CancellationToken.None);
    }

    /// <summary>Opens a day in the day view ("+2 more" of the month view).</summary>
    [RelayCommand]
    private Task OpenDayAsync(DateOnly date)
    {
        Anchor = date;
        Mode = CalendarPeriod.Day;
        return RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private void Select(CalendarEventBlockViewModel? block)
    {
        if (Selected is not null)
        {
            Selected.IsSelected = false;
        }

        Selected = block;
        if (block is not null)
        {
            block.IsSelected = true;
        }
    }

    /// <summary>
    /// New event at the next half hour; on another day at 9 o'clock: the day chosen in the month, the day shown in
    /// the day view, or the first day of the week shown.
    /// </summary>
    [RelayCommand]
    private Task NewEventAsync()
    {
        var now = LocalTime(_time.GetUtcNow());
        var date = Mode switch
        {
            CalendarPeriod.Month when SelectedDate != default => SelectedDate,
            _ => Mode == CalendarPeriod.Day || Anchor != Today ? Anchor : Today,
        };
        var minutes = date == Today ? ((int)now.TimeOfDay.TotalMinutes / 30 + 1) * 30 : 9 * 60;
        var start = CalendarLayout.At(date, Math.Min(minutes, CalendarLayout.MinutesPerDay - 30), _zone);
        return CreateAsync(start, start.AddMinutes(30), allDay: false);
    }

    /// <summary>A new event on a day of the week list: at the next half hour today, at 9 o'clock on another day.</summary>
    [RelayCommand]
    private Task NewEventOnDateAsync(DateOnly date)
    {
        SelectedDate = date;
        return NewEventOnSelectedDayAsync();
    }

    /// <summary>Creates an event over a period chosen with the mouse (time grid or month day).</summary>
    public async Task CreateAsync(DateTimeOffset start, DateTimeOffset end, bool allDay)
    {
        var calendar = _calendars.FirstOrDefault(c => !c.IsReadOnly && c.IsVisible) ?? _calendars.FirstOrDefault(c => !c.IsReadOnly);
        if (calendar is null)
        {
            return;
        }

        var item = new CalendarEvent
        {
            CalendarId = calendar.Id,
            Uid = CalendarEvent.NewUid(),
            Start = allDay ? CalendarLayout.DateInstant(DateOnly.FromDateTime(LocalTime(start).DateTime)) : start,
            End = allDay ? CalendarLayout.DateInstant(DateOnly.FromDateTime(LocalTime(end).DateTime).AddDays(DateOnly.FromDateTime(LocalTime(end).DateTime) > DateOnly.FromDateTime(LocalTime(start).DateTime) ? 0 : 1)) : end,
            IsAllDay = allDay,
            TimeZone = ZoneId,
            Reminders = allDay ? [] : [TimeSpan.FromMinutes(15)],
        };
        await OpenEditorAsync(new EventOccurrence(item, item.Start, item.End), isNew: true);
    }

    /// <summary>Opens an event (double click or Enter).</summary>
    [RelayCommand]
    private Task OpenAsync(CalendarEventBlockViewModel? block) =>
        block is null ? Task.CompletedTask : OpenEditorAsync(block.Occurrence, isNew: false);

    private async Task OpenEditorAsync(EventOccurrence occurrence, bool isNew)
    {
        var writable = _calendars.Where(c => !c.IsReadOnly).Select(c => Item(c)).ToList();
        var organizer = _services.Meetings is not { } meetings || await meetings.IsOrganizerAsync(occurrence.Event, CancellationToken.None);
        var editor = new EventEditorViewModel(_services.Events, _host, _localizer, _zone, occurrence, isNew, writable,
            readOnly: _calendars.FirstOrDefault(c => c.Id == occurrence.Event.CalendarId) is not { IsReadOnly: false }, isOrganizer: organizer)
        {
            Recipients = _services.Recipients,
            Others = _occurrences,
        };
        await _host.ShowEditorAsync(editor);
        if (editor.Change is { } change)
        {
            OfferUndo(isNew ? "calendar.undo.created" : editor.Deleted ? "calendar.undo.deleted" : "calendar.undo.saved", change, editor.Deleted ? null : editor.Saved);
            await AfterChangeAsync(isNew ? null : editor.Original, editor.Deleted ? null : editor.Saved);
        }
    }

    /// <summary>
    /// Moves or resizes an occurrence (dragged with the mouse, or moved with the keyboard). A date of a series
    /// asks first whether the whole series changes. Returns false when nothing changed.
    /// </summary>
    public async Task<bool> MoveAsync(CalendarEventBlockViewModel block, DateTimeOffset start, DateTimeOffset end)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (block.IsReadOnly || (start == block.Occurrence.Start && end == block.Occurrence.End) || end <= start)
        {
            await RefreshAsync(CancellationToken.None);
            return false;
        }

        var scope = EditScope.WholeSeries;
        if (block.Occurrence.IsPartOfSeries)
        {
            if (await _host.AskScopeAsync(deleting: false) is not { } chosen)
            {
                await RefreshAsync(CancellationToken.None);
                return false;
            }

            scope = chosen;
        }

        var (result, change) = await _services.Events.MoveAsync(block.Occurrence, start, end, scope, CancellationToken.None);
        if (!result.Saved || change is null)
        {
            await RefreshAsync(CancellationToken.None);
            return false;
        }

        // Keep the moved event selected: it is found again by its event and new start.
        _pendingSelection = (result.Event!.Id, start);
        await RefreshAsync(CancellationToken.None);
        OfferUndo("calendar.undo.moved", change, result.Event);
        await AfterChangeAsync(block.Occurrence.Event, result.Event);
        return true;
    }

    private (CalendarEventId Id, DateTimeOffset Start)? _pendingSelection;

    /// <summary>Moves the selected event by a number of minutes (keyboard), or changes its length.</summary>
    public Task<bool> NudgeAsync(int minutes, bool resize)
    {
        if (Selected is not { } block)
        {
            return Task.FromResult(false);
        }

        var occurrence = block.Occurrence;
        return resize
            ? MoveAsync(block, occurrence.Start, occurrence.End.AddMinutes(minutes) <= occurrence.Start ? occurrence.End : occurrence.End.AddMinutes(minutes))
            : MoveAsync(block, occurrence.Start.AddMinutes(minutes), occurrence.End.AddMinutes(minutes));
    }

    [RelayCommand]
    private async Task DeleteAsync(CalendarEventBlockViewModel? block)
    {
        block ??= Selected;
        if (block is null || block.IsReadOnly)
        {
            return;
        }

        var scope = EditScope.WholeSeries;
        if (block.Occurrence.IsPartOfSeries)
        {
            if (await _host.AskScopeAsync(deleting: true) is not { } chosen)
            {
                return;
            }

            scope = chosen;
        }

        if (await _services.Events.DeleteAsync(block.Occurrence, scope, CancellationToken.None) is { } change)
        {
            OfferUndo("calendar.undo.deleted", change);
            var removed = scope == EditScope.ThisOccurrence && block.Occurrence.RecurrenceId is { } date && block.Occurrence.Event.RecurrenceId is null
                ? block.Occurrence.Event with { RecurrenceRule = null, ExceptionDates = [], RecurrenceId = date, Start = block.Occurrence.Start, End = block.Occurrence.End }
                : block.Occurrence.Event;
            await AfterChangeAsync(removed, null);
        }
    }

    /// <summary>
    /// After an event with other people was created, changed, moved, deleted or put back here, whatever its calendar
    /// (Microsoft included): the user is always asked what to do with them, never left to guess. Send at once,
    /// write a message first (the message editor opens with everything filled in and the calendar part attached),
    /// or tell nobody. The organizer sends the invitation, the update or the cancellation (and a cancellation to
    /// those removed); a participant writes to the organizer and the others (a removal declines, a change is proposed).
    /// </summary>
    private async Task AfterChangeAsync(CalendarEvent? before, CalendarEvent? after)
    {
        if (_services.Meetings is not { } meetings
            || await meetings.PlanNotificationAsync(before, after, CancellationToken.None) is not { } plan)
        {
            return;
        }

        var concerned = plan.Event;
        var title = string.IsNullOrWhiteSpace(concerned.Title) ? _localizer["calendar.noTitle"] : concerned.Title;
        var key = plan.Notice switch
        {
            MeetingNotice.Invitation => "invitation",
            MeetingNotice.Update => "update",
            MeetingNotice.Cancel => "cancel",
            MeetingNotice.Decline => "decline",
            _ => "counter",
        };
        var subjectKey = plan.Notice switch
        {
            MeetingNotice.Decline => "calendar.mail.reply.subject.Declined",
            MeetingNotice.Counter => "calendar.mail.counter.subject",
            _ => $"calendar.mail.{key}.subject",
        };
        var message = plan.Organizer is { } boss
            ? _localizer.Format($"calendar.send.{key}.message", ("organizer", Label(boss)), ("names", Names(plan.Told)))
            : _localizer.Plural($"calendar.send.{key}.message", plan.Told.Count, ("names", Names(plan.Told)));

        var choice = await _host.AskNotifyAsync(_localizer[$"calendar.send.{key}.title"], message, plan.CanSendDirectly);
        if (choice == NotifyChoice.DontSend)
        {
            return;
        }

        var text = MailText(subjectKey, title, concerned);
        if (choice == NotifyChoice.Send)
        {
            Report(await meetings.SendNotificationAsync(plan, text, CancellationToken.None), plan.Told.Count);
        }
        else if (await meetings.PrepareNotificationAsync(plan, text, QuoteTexts, CancellationToken.None) is { } draft)
        {
            _host.OpenCompose(draft);
        }
        else
        {
            _host.Notify(_localizer["calendar.send.noAccount"]);
        }

        await meetings.CancelForRemovedAsync(plan, MailText("calendar.mail.cancel.subject", title, concerned), CancellationToken.None);
    }

    /// <summary>
    /// "Write to the participants…" (the event's menu): the original invitation opens as a reply to all, the event
    /// as it is now attached when the user organizes it.
    /// </summary>
    [RelayCommand]
    private async Task NotifyAsync(CalendarEventBlockViewModel? block)
    {
        block ??= Selected;
        if (block is null || _services.Meetings is not { } meetings || !block.IsMeeting)
        {
            return;
        }

        var item = block.Occurrence.Event;
        var title = string.IsNullOrWhiteSpace(item.Title) ? _localizer["calendar.noTitle"] : item.Title;
        var organizer = await meetings.IsOrganizerAsync(item, CancellationToken.None);
        var draft = await meetings.PrepareReplyToOriginalAsync(
            item, organizer ? ItipMethod.Request : ItipMethod.Counter, MailText("calendar.mail.update.subject", title, item), QuoteTexts, CancellationToken.None);
        if (draft is null)
        {
            _host.Notify(_localizer["calendar.send.noAccount"]);
            return;
        }

        // A participant writes to the others; only the organizer sends the meeting itself.
        _host.OpenCompose(organizer ? draft : draft with { Calendar = null });
    }

    /// <summary>The lines above a quoted message, as a reply from the mail list writes them.</summary>
    private QuoteTexts QuoteTexts(MessageSummary original) => MeetingTexts.Quote(original, original.Subject, _localizer);

    private static string Label(Attendee person) => string.IsNullOrWhiteSpace(person.Name) ? person.Email : person.Name;

    /// <summary>"Sam", "Sam and Bob", "Sam, Bob and Ann", "Sam, Bob, Ann and 2 more".</summary>
    private string Names(IReadOnlyList<Attendee> people)
    {
        var names = people.Select(Label).ToList();
        if (names.Count is 2 or 3)
        {
            return _localizer.Format("calendar.send.and", ("first", DisplayText.List(_localizer, names.Take(names.Count - 1))), ("last", names[^1]));
        }

        var shown = DisplayText.List(_localizer, names.Take(3));
        return names.Count > 3 ? _localizer.Plural("calendar.send.andMore", names.Count - 3, ("names", shown)) : shown;
    }

    /// <summary>Says what became of a message to the participants: sent, or why nobody was told.</summary>
    private void Report(Application.Compose.SendRequestResult? result, int count)
    {
        _host.Notify(result is null ? _localizer["calendar.send.noAccount"]
            : result.Accepted ? _localizer.Plural("calendar.send.done", count)
            : _localizer["calendar.send.failed"]);
    }

    /// <summary>The text of an invitation message: what, when, where, notes.</summary>
    private InvitationText MailText(string subjectKey, string title, CalendarEvent item)
    {
        var when = MeetingTexts.When(item.Start, item.End, item.IsAllDay, _zone, _localizer);
        var lines = new List<string> { title, when };
        if (!string.IsNullOrWhiteSpace(item.Location))
        {
            lines.Add(item.Location);
        }

        if (!string.IsNullOrWhiteSpace(item.Description))
        {
            lines.Add(string.Empty);
            lines.Add(item.Description);
        }

        return new InvitationText(_localizer.Format(subjectKey, ("title", title)), string.Join('\n', lines));
    }

    // Shown or hidden calendars are saved one at a time: quick clicks never run two saves side by side.
    private readonly SemaphoreSlim _toggles = new(1, 1);

    /// <summary>
    /// Saves whether a calendar is shown, then shows the period again. Clicks made while a save runs are saved
    /// next, from the state the box shows then (a box clicked twice saves nothing).
    /// </summary>
    internal async Task ToggleCalendarAsync(CalendarItemViewModel item)
    {
        await _toggles.WaitAsync();
        try
        {
            if (item.Calendar.IsVisible == item.IsVisible)
            {
                return;
            }

            var saved = await _services.Setup.SetVisibleAsync(item.Calendar, item.IsVisible, CancellationToken.None);
            _calendars = [.. _calendars.Select(c => c.Id == saved.Id ? saved : c)];
            item.Calendar = saved;
        }
        finally
        {
            _toggles.Release();
        }

        await RefreshAsync(CancellationToken.None);
    }

    /// <summary>
    /// Offers to undo a change; undone, an event with other people asks again whether to tell them, since they may
    /// have received the change (<paramref name="current"/>: the event as the change left it, null when deleted).
    /// </summary>
    /// <summary>Wait after a key before the calendar is searched.</summary>
    public static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(200);

    private CancellationTokenSource? _searching;

    /// <summary>Words searched in the events of the visible calendars (the header's search field, on the calendar page).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching))]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Events found, one line each, shown in place of the grid while <see cref="SearchText"/> is not empty.</summary>
    public ObservableCollection<CalendarSearchResultViewModel> SearchResults { get; } = [];

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>The search is done and found nothing.</summary>
    [ObservableProperty]
    public partial bool HasNoSearchResults { get; set; }

    /// <summary>The search running (tests).</summary>
    internal Task SearchTask { get; private set; } = Task.CompletedTask;

    partial void OnSearchTextChanged(string value)
    {
        _searching?.Cancel();
        _searching?.Dispose();
        _searching = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            SearchResults.Clear();
            HasNoSearchResults = false;
            SearchTask = Task.CompletedTask;
            return;
        }

        var searching = _searching = new CancellationTokenSource();
        SearchTask = SearchAsync(value, searching.Token);
        UiTasks.Observe(SearchTask);
    }

    private async Task SearchAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(SearchDelay, _time, cancellationToken);
            var found = await _services.Queries.SearchAsync(text, _time.GetUtcNow(), cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            _shownCalendars = _calendars.ToDictionary(c => c.Id, c => (Info: c, Item: Item(c)));
            SearchResults.Clear();
            foreach (var occurrence in found)
            {
                SearchResults.Add(SearchResult(occurrence));
            }

            HasNoSearchResults = SearchResults.Count == 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Another word typed.
        }
    }

    private CalendarSearchResultViewModel SearchResult(EventOccurrence occurrence)
    {
        var (_, item) = _shownCalendars.TryGetValue(occurrence.Event.CalendarId, out var shown) ? shown : (null, null);
        var calendar = _calendars.FirstOrDefault(c => c.Id == occurrence.Event.CalendarId);
        var color = Math.Abs(calendar?.Color ?? 0) % DisplayFormat.AvatarPaletteSize;
        var title = string.IsNullOrWhiteSpace(occurrence.Event.Title) ? _localizer["calendar.noTitle"] : occurrence.Event.Title;
        var date = DateOnly.FromDateTime(LocalTime(occurrence.Start).DateTime);
        var dateText = date.ToString("D", _localizer.Culture);
        var time = IsWholeDay(occurrence) ? _localizer["calendar.allDay"] : TimeRange(occurrence);
        var owner = item?.Label ?? string.Empty;
        return new CalendarSearchResultViewModel(occurrence, title, dateText, time, owner, $"Brush.Avatar.{color}", this)
        {
            IsPast = occurrence.End <= _time.GetUtcNow(),
            AccessibleName = _localizer.Format("calendar.event.accessible", ("title", title), ("time", time), ("date", dateText), ("calendar", owner)),
        };
    }

    /// <summary>Leaves the search: the grid comes back as it was.</summary>
    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    /// <summary>Shows the day of an event found, the event selected, and leaves the search.</summary>
    [RelayCommand]
    private Task OpenSearchResultAsync(CalendarSearchResultViewModel? result)
    {
        if (result is null)
        {
            return Task.CompletedTask;
        }

        SearchText = string.Empty;
        return ShowOccurrenceAsync(result.Occurrence);
    }

    /// <summary>Whether calendars can be imported from and written to .ics files.</summary>
    public bool HasFiles => _services.Files is not null;

    /// <summary>Puts the events of .ics files chosen by the user into a calendar, with undo.</summary>
    [RelayCommand]
    private async Task ImportAsync(CalendarItemViewModel? calendar)
    {
        if (calendar is null || _services.Files is not { } files)
        {
            return;
        }

        var picked = await _host.PickFilesAsync(_localizer["calendar.import.title"]);
        int added = 0, updated = 0;
        var refused = false;
        var before = new List<CalendarEvent>();
        var created = new List<CalendarEventId>();
        foreach (var file in picked)
        {
            var result = await files.ImportAsync(calendar.Calendar.Id, DecodeText(file.Content), CancellationToken.None);
            if (result.Problem != CalendarImportProblem.None)
            {
                _host.Notify(_localizer.Format($"calendar.import.problem.{result.Problem}", ("file", file.Name)));
                refused = true;
                continue;
            }

            added += result.Added;
            updated += result.Updated;
            before.AddRange(result.Change?.Before ?? []);
            created.AddRange(result.Change?.Created ?? []);
        }

        if (added + updated > 0)
        {
            await RefreshAsync(CancellationToken.None);
            var change = new EventChange(before, created);
            _host.OfferUndo(_localizer.Plural("calendar.import.done", added + updated), () => UiTasks.Observe(UndoAsync(change, null)));
        }
        else if (picked.Count > 0 && !refused)
        {
            _host.Notify(_localizer["calendar.import.nothing"]);
        }
    }

    /// <summary>Writes a calendar to an .ics file chosen by the user.</summary>
    [RelayCommand]
    private async Task ExportAsync(CalendarItemViewModel? calendar)
    {
        if (calendar is null || _services.Files is not { } files)
        {
            return;
        }

        if (await files.ExportAsync(calendar.Calendar.Id, CancellationToken.None) is not { } text)
        {
            _host.Notify(_localizer["calendar.export.empty"]);
            return;
        }

        var type = new Services.SaveFileType(_localizer["calendar.export.type"], "*.ics", "ics");
        try
        {
            await using var stream = await _host.SaveFileAsync(_localizer["calendar.export.title"], SafeFileName(calendar.Label) + ".ics", type);
            if (stream is null)
            {
                return;
            }

            var bytes = new System.Text.UTF8Encoding(false).GetBytes(text);
            await stream.WriteAsync(bytes);
            _host.Notify(_localizer["calendar.export.done"]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _host.Notify(_localizer["calendar.export.failed"]);
        }
    }

    /// <summary>A calendar's name as a file name: characters a file system refuses left out.</summary>
    private static string SafeFileName(string name)
    {
        var cleaned = new string([.. name.Where(c => !Path.GetInvalidFileNameChars().Contains(c) && c is not (':' or '/' or '\\'))]).Trim().TrimEnd('.');
        return cleaned.Length == 0 ? "calendar" : cleaned.Length > 100 ? cleaned[..100] : cleaned;
    }

    /// <summary>The text of an .ics file: UTF-8 (with or without its mark), as RFC 5545 requires.</summary>
    private static string DecodeText(byte[] content) => new System.Text.UTF8Encoding(false).GetString(content).TrimStart('﻿');

    private void OfferUndo(string key, EventChange change, CalendarEvent? current = null) =>
        _host.OfferUndo(_localizer[key], () => UiTasks.Observe(UndoAsync(change, current)));

    private async Task UndoAsync(EventChange change, CalendarEvent? current)
    {
        var restored = await _services.Events.UndoAsync(change, CancellationToken.None);
        var main = restored.FirstOrDefault(e => e.RecurrenceId is null) ?? restored.FirstOrDefault();
        if (main is not null || current is not null)
        {
            await AfterChangeAsync(current, main);
        }
    }

    private string ZoneId =>
        _zone.HasIanaId ? _zone.Id
        : TimeZoneInfo.TryConvertWindowsIdToIanaId(_zone.Id, out var iana) ? iana
        : "UTC";

    // Raised by the use cases on any thread: the views are rebuilt on the UI thread only.
    private void OnEventsChanged(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => UiTasks.Observe(RefreshAsync(CancellationToken.None)));

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        Hours = HourLabels(_localizer.Culture);
        OnPropertyChanged(nameof(Hours));
        ListMerge.Apply(Calendars, [.. _calendars.Select(Item)], c => c.Calendar.Id, c => c.Calendar.Id, c => c, (_, _) => false);

        UiTasks.Observe(RefreshAsync(CancellationToken.None));
    }

    public void Dispose()
    {
        // Released once: the shell and the window being closed may both release it.
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.Events.Changed -= OnEventsChanged;
        _localizer.PropertyChanged -= OnLanguageChanged;
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        _searching?.Cancel();
        _searching?.Dispose();
        _searching = null;
        _toggles.Dispose();
    }

    private bool _disposed;
}

/// <summary>A day column (day and week views) or a day cell (month view).</summary>
public sealed partial class CalendarDayViewModel(DateOnly date, bool isToday, bool isOtherMonth, string header) : ObservableObject
{
    public const int MonthVisibleEvents = 3;

    public DateOnly Date { get; } = date;

    public bool IsToday { get; } = isToday;

    public bool IsOtherMonth { get; } = isOtherMonth;

    /// <summary>A day before today, dimmed in the week list.</summary>
    public bool IsPast { get; init; }

    /// <summary>The events of the day in order for the week list: whole-day ones first, then by start.</summary>
    public IReadOnlyList<CalendarEventBlockViewModel> Listed => [.. AllDay, .. Events.OrderBy(e => e.StartMinute).ThenBy(e => e.EndMinute)];

    public bool HasListed => AllDay.Count + Events.Count > 0;

    public string Header { get; } = header;

    /// <summary>The weekday, shortened, above the day number in a phone's week.</summary>
    public string Weekday { get; init; } = string.Empty;

    public string DayNumber => Date.Day.ToString(CultureInfo.CurrentCulture);

    public int NowMinutes { get; init; }

    public ObservableCollection<CalendarEventBlockViewModel> Events { get; } = [];

    public ObservableCollection<CalendarEventBlockViewModel> AllDay { get; } = [];

    [ObservableProperty]
    public partial int MoreCount { get; set; }

    [ObservableProperty]
    public partial string MoreText { get; set; } = string.Empty;

    public bool HasMore => MoreCount > 0;

    /// <summary>The load bar of the day in the phone's month: one segment per event.</summary>
    public ObservableCollection<CalendarLoadSegment> Load { get; } = [];

    /// <summary>The day whose programme is shown under the phone's month.</summary>
    [ObservableProperty]
    public partial bool IsSelectedDay { get; set; }

    partial void OnMoreCountChanged(int value) => OnPropertyChanged(nameof(HasMore));
}

/// <summary>A week of the month view.</summary>
public sealed partial class CalendarWeekViewModel : ObservableObject
{
    public ObservableCollection<CalendarDayViewModel> Days { get; } = [];

    /// <summary>False when the month is folded down to another week.</summary>
    [ObservableProperty]
    public partial bool IsShown { get; set; } = true;
}

/// <summary>An event as drawn in a day: a block placed by minutes and by column among overlapping events.</summary>
public sealed partial class CalendarEventBlockViewModel(EventOccurrence occurrence, DateOnly date, int dayIndex, string title, string timeText, string colorKey, string fillKey) : ObservableObject
{
    public EventOccurrence Occurrence { get; } = occurrence;

    /// <summary>The day this block is drawn in (an event over midnight has a block on each day).</summary>
    public DateOnly Date { get; } = date;

    public int DayIndex { get; } = dayIndex;

    public string Title { get; } = title;

    public string TimeText { get; } = timeText;

    /// <summary>Start time alone, before the title in the month view.</summary>
    public string ShortTime { get; init; } = string.Empty;

    public string Location => Occurrence.Event.Location;

    public bool HasLocation => !string.IsNullOrWhiteSpace(Location);

    public bool IsRecurring => Occurrence.IsPartOfSeries;

    public string ColorKey { get; } = colorKey;

    public string FillKey { get; } = fillKey;

    public int StartMinute { get; init; }

    public int EndMinute { get; init; }

    public int Column { get; set; }

    public int Columns { get; set; } = 1;

    public bool IsReadOnly { get; init; }

    public bool CanDelete => !IsReadOnly;

    /// <summary>An event with other people: its menu offers to write to them.</summary>
    public bool IsMeeting => Occurrence.Event.IsMeeting;

    public string AccessibleName { get; init; } = string.Empty;

    /// <summary>The account and calendar of the event ("ada@example.org · Work"), on the block and in its tooltip.</summary>
    public string CalendarText { get; init; } = string.Empty;

    /// <summary>Title, time, place and calendar, one per line: the tooltip of the block.</summary>
    public string Details { get; init; } = string.Empty;

    /// <summary>Long and wide enough to show the calendar under the time (an hour and a half or more, alone in its column).</summary>
    public bool ShowCalendar => EndMinute - StartMinute >= 90 && Columns == 1 && CalendarText.Length > 0;

    /// <summary>First letter of the account's address, on a badge in the calendar's colour on every block.</summary>
    public string OwnerInitial { get; init; } = string.Empty;

    public bool HasOwnerInitial => OwnerInitial.Length > 0;

    public string BadgeForegroundKey => $"{ColorKey}.Foreground";

    /// <summary>Short events show title and time on one line.</summary>
    public bool IsShort => EndMinute - StartMinute < 45;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Same event and same date: found again after a refresh.</summary>
    public string Key => $"{Occurrence.Event.Id.Value}|{Occurrence.Start.UtcTicks}";
}

/// <summary>One event found by the calendar search: its date, time, place and calendar.</summary>
public sealed class CalendarSearchResultViewModel(EventOccurrence occurrence, string title, string dateText, string timeText, string calendarText, string colorKey, CalendarViewModel page)
{
    public EventOccurrence Occurrence { get; } = occurrence;

    public string Title { get; } = title;

    public string DateText { get; } = dateText;

    public string TimeText { get; } = timeText;

    public string Location => Occurrence.Event.Location;

    public bool HasLocation => !string.IsNullOrWhiteSpace(Location);

    public string CalendarText { get; } = calendarText;

    public string ColorKey { get; } = colorKey;

    public bool IsRecurring => Occurrence.IsPartOfSeries;

    /// <summary>Over already: shown dimmed, after the coming ones.</summary>
    public bool IsPast { get; init; }

    public string AccessibleName { get; init; } = string.Empty;

    public CalendarViewModel Page { get; } = page;
}

/// <summary>A calendar in the list of the calendar page: its colour, the address it belongs to, its name, shown or hidden.</summary>
public sealed partial class CalendarItemViewModel : ObservableObject
{
    private readonly CalendarViewModel _owner;

    public CalendarItemViewModel(CalendarInfo calendar, string owner, string subtitle, string label, CalendarViewModel page)
    {
        _owner = page;
        Calendar = calendar;
        Owner = owner;
        Subtitle = subtitle;
        Label = label;
        _isVisible = calendar.IsVisible;
        ColorKey = $"Brush.Avatar.{Math.Abs(calendar.Color) % DisplayFormat.AvatarPaletteSize}";
    }

    /// <summary>The address of the account the calendar belongs to ("On this computer" without account).</summary>
    public string Owner { get; }

    /// <summary>The calendar's own name, shown small under the address (empty when it has none).</summary>
    public string Subtitle { get; }

    public bool HasSubtitle => Subtitle.Length > 0;

    /// <summary>Address and name on one line, for the events and screen readers.</summary>
    public string Label { get; }

    public CalendarInfo Calendar { get; set; }

    public string ColorKey { get; }

    /// <summary>Events can be put into it (an .ics file).</summary>
    public bool CanImport => !Calendar.IsReadOnly && _owner.HasFiles;

    public bool CanExport => _owner.HasFiles;

    public CalendarViewModel Page => _owner;

    private bool _isVisible;

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            // The box follows the click at once; the save runs after the ones already asked (never two at once).
            if (SetProperty(ref _isVisible, value))
            {
                UiTasks.Observe(_owner.ToggleCalendarAsync(this));
            }
        }
    }

    public override string ToString() => Label;
}

/// <summary>The small month in the side bar: a date to go to, the period shown highlighted.</summary>
public sealed partial class MiniMonthViewModel : ObservableObject
{
    private DateOnly _month;
    private DateOnly _today;
    private DayOfWeek _firstDay;
    private CultureInfo _culture = CultureInfo.InvariantCulture;
    private (DateOnly First, DateOnly Last) _shown;

    public ObservableCollection<MiniDayViewModel> Days { get; } = [];

    public ObservableCollection<string> WeekdayNames { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    internal void Show(DateOnly anchor, DateOnly today, DayOfWeek firstDay, CultureInfo culture, DateOnly shownFirst, DateOnly shownLast)
    {
        (_month, _today, _firstDay, _culture, _shown) = (new DateOnly(anchor.Year, anchor.Month, 1), today, firstDay, culture, (shownFirst, shownLast));
        Render();
    }

    internal bool Contains(DateOnly date) => Days.Any(d => d.Date == date);

    [RelayCommand]
    private void PreviousMonth()
    {
        _month = _month.AddMonths(-1);
        Render();
    }

    [RelayCommand]
    private void NextMonth()
    {
        _month = _month.AddMonths(1);
        Render();
    }

    private void Render()
    {
        Title = _month.ToString(_culture.DateTimeFormat.YearMonthPattern, _culture);
        WeekdayNames.Clear();
        for (var i = 0; i < 7; i++)
        {
            WeekdayNames.Add(_culture.DateTimeFormat.GetShortestDayName((DayOfWeek)(((int)_firstDay + i) % 7)));
        }

        Days.Clear();
        var first = CalendarLayout.StartOfWeek(_month, _firstDay);
        for (var i = 0; i < 42; i++)
        {
            var date = first.AddDays(i);
            Days.Add(new MiniDayViewModel(date, date.Day.ToString(_culture), date.Month != _month.Month, date == _today, date >= _shown.First && date <= _shown.Last)
            {
                AccessibleName = date.ToString("D", _culture),
            });
        }
    }
}

/// <summary>A date of the mini month.</summary>
public sealed record MiniDayViewModel(DateOnly Date, string Text, bool IsOtherMonth, bool IsToday, bool IsShown)
{
    public string AccessibleName { get; init; } = string.Empty;
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Calendar;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A time of day offered in the editor (every quarter of an hour).</summary>
public sealed record TimeSlot(int Minutes, string Text)
{
    public override string ToString() => Text;
}

/// <summary>A choice of a list in the editor, with its label already translated.</summary>
public sealed record EditorChoice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The event editor: title, calendar, dates and times (or whole days), repetition, reminder, place and
/// notes. Saving checks the event; a date of a series asks whether the change is for this date only.
/// </summary>
public sealed partial class EventEditorViewModel : ObservableObject, IOverlayPage
{
    /// <summary>Escape: closes the list of people offered when it is open, else the editor (as Cancel).</summary>
    void IOverlayPage.RequestClose()
    {
        if (IsSuggesting)
        {
            IsSuggesting = false;
            return;
        }

        Cancel();
    }

    /// <summary>The list of people offered under the participants field is open (the view keeps it in step).</summary>
    [ObservableProperty]
    public partial bool IsSuggesting { get; set; }

    private static readonly int[] ReminderMinutes = [-1, 0, 5, 10, 15, 30, 60, 120, 1440, 2880, 10080];

    private readonly ManageEvents _events;
    private readonly ICalendarHost _host;
    private readonly Localizer _localizer;
    private readonly TimeZoneInfo _zone;
    private readonly EventOccurrence _occurrence;
    private readonly string? _customRule;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TimeSpan _duration;
    private bool _adjusting;

    public EventEditorViewModel(ManageEvents events, ICalendarHost host, Localizer localizer, TimeZoneInfo zone, EventOccurrence occurrence,
        bool isNew, IReadOnlyList<CalendarItemViewModel> calendars, bool readOnly, bool isOrganizer = true)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(localizer);
        _events = events;
        _host = host;
        _localizer = localizer;
        _zone = zone;
        _occurrence = occurrence;
        IsNew = isNew;
        IsReadOnly = readOnly;
        var item = occurrence.Event;
        DialogTitle = localizer[isNew ? "event.title.new" : readOnly ? "event.title.view" : "event.title.edit"];

        TimeSlots = [.. Enumerable.Range(0, 96).Select(i => Slot(i * 15))];
        Calendars = [.. calendars];
        SelectedCalendar = Calendars.FirstOrDefault(c => c.Calendar.Id == item.CalendarId) ?? Calendars.FirstOrDefault();
        CanChangeCalendar = !readOnly && (isNew || !occurrence.IsPartOfSeries);

        Subject = item.Title;
        Location = item.Location;
        Description = item.Description;
        IsAllDay = item.IsAllDay;
        var localStart = Local(occurrence.Start);
        var localEnd = Local(occurrence.End);
        if (item.IsAllDay)
        {
            StartDate = occurrence.Start.UtcDateTime.Date;
            EndDate = occurrence.End.UtcDateTime.Date.AddDays(-1) < StartDate ? StartDate : occurrence.End.UtcDateTime.Date.AddDays(-1);
            StartTime = SlotFor(9 * 60);
            EndTime = SlotFor(10 * 60);
        }
        else
        {
            StartDate = localStart.Date;
            EndDate = localEnd.Date;
            StartTime = SlotFor((int)localStart.TimeOfDay.TotalMinutes);
            EndTime = SlotFor((int)localEnd.TimeOfDay.TotalMinutes);
        }

        _duration = occurrence.End - occurrence.Start;

        var repeat = SimpleRecurrence.Parse(item.RecurrenceId is null ? item.RecurrenceRule : null, localStart);
        _customRule = repeat.Kind == RepeatKind.Custom ? item.RecurrenceRule : null;
        RepeatOptions = [.. Enum.GetValues<RepeatKind>().Where(k => k != RepeatKind.Custom || _customRule is not null).Select(k => new EditorChoice<RepeatKind>(k, RepeatLabel(k, localStart)))];
        SelectedRepeat = RepeatOptions.First(o => o.Value == repeat.Kind);
        RepeatEndOptions = [.. Enum.GetValues<RepeatEnd>().Select(e => new EditorChoice<RepeatEnd>(e, localizer[$"event.repeat.end.{e}"]))];
        SelectedRepeatEnd = RepeatEndOptions.First(o => o.Value == repeat.End);
        RepeatUntil = repeat.Until?.ToDateTime(TimeOnly.MinValue) ?? localStart.Date.AddMonths(3);
        RepeatCount = repeat.Count;
        // A date of a series is changed alone or with the series: its repetition is the series' one.
        CanChangeRepeat = !readOnly && item.RecurrenceId is null;

        IsOrganizer = isOrganizer;
        // Someone invited shows the people of the event.
        Attendees.CollectionChanged += (_, _) => ShowPeople |= Attendees.Count > 0;
        foreach (var attendee in item.Attendees.Where(a => item.Organizer is null || !a.Is(item.Organizer.Email)))
        {
            Attendees.Add(new AttendeeItemViewModel(attendee, localizer, this));
        }

        OrganizerText = item.Organizer is { } organizer && !isOrganizer
            ? localizer.Format("event.organizer", ("name", string.IsNullOrWhiteSpace(organizer.Name) ? organizer.Email : organizer.Name))
            : string.Empty;

        ReminderOptions = [.. ReminderMinutes.Select(m => new EditorChoice<int>(m, ReminderLabel(m)))];
        foreach (var minutes in item.Reminders.Select(r => (int)r.TotalMinutes).Distinct())
        {
            _reminders.Add(minutes);
            if (!ReminderOptions.Any(o => o.Value == minutes))
            {
                AddReminderOption(minutes);
            }
        }
    }

    public string DialogTitle { get; }

    public bool IsNew { get; }

    public bool IsReadOnly { get; }

    public bool IsEditable => !IsReadOnly;

    public bool CanDelete => !IsNew && !IsReadOnly;

    public bool CanChangeCalendar { get; }

    public bool CanChangeRepeat { get; }

    /// <summary>The times offered: every quarter of an hour, and the time of the event when it falls between two.</summary>
    public ObservableCollection<TimeSlot> TimeSlots { get; }

    /// <summary>The start time as a time of day (the time picker of a phone, to the minute).</summary>
    public TimeSpan? StartClock
    {
        get => StartTime is { } slot ? TimeSpan.FromMinutes(slot.Minutes) : null;
        set
        {
            if (value is { } time)
            {
                StartTime = SlotFor((int)time.TotalMinutes);
            }
        }
    }

    /// <summary>The end time as a time of day (the time picker of a phone, to the minute).</summary>
    public TimeSpan? EndClock
    {
        get => EndTime is { } slot ? TimeSpan.FromMinutes(slot.Minutes) : null;
        set
        {
            if (value is { } time)
            {
                EndTime = SlotFor((int)time.TotalMinutes);
            }
        }
    }

    /// <summary>Times are shown on a 24-hour clock in the language of the interface (no AM/PM).</summary>
    public bool Uses24HourClock => !_localizer.Culture.DateTimeFormat.ShortTimePattern.Contains('h', StringComparison.Ordinal);

    /// <summary>Whether the user organizes this event (only the organizer chooses the participants).</summary>
    public bool IsOrganizer { get; }

    public bool CanEditAttendees => IsEditable && IsOrganizer;

    /// <summary>"Organizer: Sam", for a meeting the user was invited to.</summary>
    public string OrganizerText { get; }

    public bool HasOrganizerText => OrganizerText.Length > 0;

    /// <summary>The participants, organizer aside.</summary>
    public ObservableCollection<AttendeeItemViewModel> Attendees { get; } = [];

    /// <summary>Addresses being typed in "Add people".</summary>
    [ObservableProperty]
    public partial string NewAttendee { get; set; } = string.Empty;

    /// <summary>The event as saved (null until saved).</summary>
    public CalendarEvent? Saved { get; private set; }

    /// <summary>The event as it was when the editor opened.</summary>
    public CalendarEvent Original => _occurrence.Event;

    /// <summary>Adds the addresses typed (several at once, separated by commas or semicolons).</summary>
    [RelayCommand]
    private void AddAttendee()
    {
        if (string.IsNullOrWhiteSpace(NewAttendee))
        {
            return;
        }

        var parsed = Domain.Mail.ComposeRules.ParseRecipients(NewAttendee);
        foreach (var address in parsed.Addresses)
        {
            if (!Attendees.Any(a => a.Attendee.Is(address.Address)))
            {
                Attendees.Add(new AttendeeItemViewModel(new Attendee(address.Address, address.Name ?? string.Empty), _localizer, this));
            }
        }

        NewAttendee = parsed.Invalid.Count > 0 ? DisplayText.List(_localizer, parsed.Invalid) : string.Empty;
        ErrorText = parsed.Invalid.Count > 0 ? _localizer.Format("event.attendee.invalid", ("address", parsed.Invalid[0])) : string.Empty;
    }

    internal void Remove(AttendeeItemViewModel item) => Attendees.Remove(item);

    /// <summary>People offered when inviting (none: addresses are typed in full).</summary>
    public Application.Compose.RecipientSuggestions? Recipients { get; init; }

    /// <summary>
    /// People to offer for the address being typed (<paramref name="typed"/>, up to the caret), from the contacts and
    /// the local cache, without those already invited nor the organizer.
    /// </summary>
    public async Task<IReadOnlyList<RecipientSuggestionItem>> SuggestAttendeesAsync(string typed, CancellationToken cancellationToken)
    {
        if (Recipients is null || !CanEditAttendees)
        {
            return [];
        }

        var chosen = Attendees.Select(a => a.Attendee.Email).Concat(Original.Organizer is { } organizer ? [organizer.Email] : []).ToList();
        var found = await Recipients.SuggestAsync(typed, chosen, cancellationToken);
        return [.. found.Select(a => new RecipientSuggestionItem(a, Recipients.SavedNameOf(a.Address)))];
    }

    /// <summary>
    /// Takes a person offered: the address being typed (after the last comma or semicolon) becomes theirs, then
    /// everything typed is added as participants.
    /// </summary>
    public void AcceptSuggestion(RecipientSuggestionItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var typed = NewAttendee;
        var cut = typed.LastIndexOfAny([',', ';']);
        var before = cut < 0 ? string.Empty : typed[..(cut + 1)];
        NewAttendee = before + Domain.Mail.ComposeRules.FormatRecipients([item.Address]);
        AddAttendee();
    }

    partial void OnNewAttendeeChanged(string value) => ErrorText = string.Empty;

    public ObservableCollection<CalendarItemViewModel> Calendars { get; }

    public ObservableCollection<EditorChoice<RepeatKind>> RepeatOptions { get; }

    public IReadOnlyList<EditorChoice<RepeatEnd>> RepeatEndOptions { get; }

    public ObservableCollection<EditorChoice<int>> ReminderOptions { get; }

    [ObservableProperty]
    public partial CalendarItemViewModel? SelectedCalendar { get; set; }

    [ObservableProperty]
    public partial string Subject { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Location { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTimes))]
    public partial bool IsAllDay { get; set; }

    public bool ShowTimes => !IsAllDay;

    [ObservableProperty]
    public partial DateTime? StartDate { get; set; }

    [ObservableProperty]
    public partial TimeSlot? StartTime { get; set; }

    [ObservableProperty]
    public partial DateTime? EndDate { get; set; }

    [ObservableProperty]
    public partial TimeSlot? EndTime { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Repeats))]
    public partial EditorChoice<RepeatKind>? SelectedRepeat { get; set; }

    public bool Repeats => SelectedRepeat is { Value: not RepeatKind.None and not RepeatKind.Custom };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EndsOnDate), nameof(EndsAfterCount))]
    public partial EditorChoice<RepeatEnd>? SelectedRepeatEnd { get; set; }

    public bool EndsOnDate => SelectedRepeatEnd?.Value == RepeatEnd.OnDate;

    public bool EndsAfterCount => SelectedRepeatEnd?.Value == RepeatEnd.AfterCount;

    [ObservableProperty]
    public partial DateTime? RepeatUntil { get; set; }

    [ObservableProperty]
    public partial decimal? RepeatCount { get; set; }


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>What saving or deleting changed, for the undo bar (null: nothing changed).</summary>
    public EventChange? Change { get; private set; }

    public bool Deleted { get; private set; }

    /// <summary>Completes when the editor is closed (saved, deleted or cancelled).</summary>
    public Task Closed => _closed.Task;

    public event EventHandler? CloseRequested;

    // The end follows the start, keeping the length, as in every calendar.
    partial void OnStartDateChanged(DateTime? value)
    {
        KeepLength();
        OnPropertyChanged(nameof(WhenSummary));
        WhenChanged();
    }

    partial void OnStartTimeChanged(TimeSlot? value)
    {
        OnPropertyChanged(nameof(StartClock));
        KeepLength();
        OnPropertyChanged(nameof(WhenSummary));
        WhenChanged();
    }

    partial void OnEndDateChanged(DateTime? value)
    {
        RememberLength();
        OnPropertyChanged(nameof(WhenSummary));
        WhenChanged();
    }

    partial void OnEndTimeChanged(TimeSlot? value)
    {
        OnPropertyChanged(nameof(EndClock));
        RememberLength();
        OnPropertyChanged(nameof(WhenSummary));
        WhenChanged();
    }

    partial void OnIsAllDayChanged(bool value)
    {
        OnPropertyChanged(nameof(WhenSummary));
        WhenChanged();
    }

    /// <summary>"Sun, Oct 25 · 3:00 PM – 4:00 PM" (or the dates of a whole-day event), in the header of the editor.</summary>
    public string WhenSummary
    {
        get
        {
            if (StartDate is not { } start)
            {
                return string.Empty;
            }

            var culture = _localizer.Culture;
            var first = start.ToString(culture.DateTimeFormat.MonthDayPattern, culture);
            var day = _localizer.Format("event.summary.day", ("weekday", start.ToString("ddd", culture)), ("date", first));
            if (IsAllDay)
            {
                return EndDate is { } end && end.Date > start.Date
                    ? _localizer.Format("calendar.time.range", ("start", day), ("end", _localizer.Format("event.summary.day", ("weekday", end.ToString("ddd", culture)), ("date", end.ToString(culture.DateTimeFormat.MonthDayPattern, culture)))))
                    : _localizer.Format("event.summary.allDay", ("day", day));
            }

            var range = _localizer.Format("calendar.time.range", ("start", StartTime?.Text ?? string.Empty), ("end", EndTime?.Text ?? string.Empty));
            return EndDate is { } last && last.Date > start.Date
                ? _localizer.Format("event.summary.days", ("day", day), ("range", range), ("last", last.ToString(culture.DateTimeFormat.MonthDayPattern, culture)))
                : _localizer.Format("event.summary.time", ("day", day), ("range", range));
        }
    }

    private void KeepLength()
    {
        if (_adjusting || StartDate is null || StartTime is null || EndDate is null)
        {
            return;
        }

        _adjusting = true;
        var end = StartDate.Value.AddMinutes(StartTime.Minutes) + (_duration > TimeSpan.Zero ? _duration : TimeSpan.FromMinutes(30));
        EndDate = end.Date;
        EndTime = SlotFor((int)end.TimeOfDay.TotalMinutes);
        _adjusting = false;
    }

    private void RememberLength()
    {
        if (_adjusting || StartDate is null || StartTime is null || EndDate is null || EndTime is null)
        {
            return;
        }

        var length = EndDate.Value.AddMinutes(EndTime.Minutes) - StartDate.Value.AddMinutes(StartTime.Minutes);
        if (length > TimeSpan.Zero)
        {
            _duration = length;
        }
    }

    /// <summary>The event as filled in, or null with <see cref="ErrorText"/> set.</summary>
    internal CalendarEvent? Build()
    {
        if (SelectedCalendar is null || StartDate is null || EndDate is null || (!IsAllDay && (StartTime is null || EndTime is null)))
        {
            // Each missing piece says what is missing, not that the end is before the start.
            ErrorText = _localizer[SelectedCalendar is null ? "event.problem.NoCalendar"
                : StartDate is null || EndDate is null ? "event.problem.NoDate"
                : "event.problem.NoTime"];
            return null;
        }

        var startDay = DateOnly.FromDateTime(StartDate.Value);
        var endDay = DateOnly.FromDateTime(EndDate.Value);
        DateTimeOffset start, end;
        if (IsAllDay)
        {
            start = CalendarLayout.DateInstant(startDay);
            end = CalendarLayout.DateInstant((endDay < startDay ? startDay : endDay).AddDays(1));
        }
        else
        {
            start = CalendarLayout.At(startDay, StartTime!.Minutes, _zone);
            end = CalendarLayout.At(endDay, EndTime!.Minutes, _zone);
        }

        var item = _occurrence.Event;
        var localStart = IsAllDay ? new DateTimeOffset(StartDate.Value, TimeSpan.Zero) : Local(start);
        var repeat = new SimpleRecurrence(
            SelectedRepeat?.Value ?? RepeatKind.None,
            SelectedRepeatEnd?.Value ?? RepeatEnd.Never,
            RepeatUntil is { } until ? DateOnly.FromDateTime(until) : null,
            (int)(RepeatCount ?? 10));
        return item with
        {
            CalendarId = SelectedCalendar.Calendar.Id,
            Title = Subject,
            Location = Location,
            Description = Description,
            IsAllDay = IsAllDay,
            Start = start,
            End = end,
            RecurrenceRule = item.RecurrenceId is null ? repeat.ToRule(localStart, IsAllDay, _customRule) : null,
            Reminders = [.. _reminders.Select(m => TimeSpan.FromMinutes(m))],
            Attendees = [.. item.Attendees.Where(a => item.Organizer is not null && a.Is(item.Organizer.Email)), .. Attendees.Select(a => a.Attendee)],
        };
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsReadOnly || IsBusy)
        {
            return;
        }

        ErrorText = string.Empty;
        if (!string.IsNullOrWhiteSpace(NewAttendee))
        {
            AddAttendee(); // an address typed but not added yet counts
            if (HasError)
            {
                return;
            }
        }

        if (Build() is not { } edited)
        {
            return;
        }

        var scope = EditScope.WholeSeries;
        if (!IsNew && _occurrence.IsPartOfSeries)
        {
            if (await _host.AskScopeAsync(deleting: false) is not { } chosen)
            {
                return;
            }

            scope = chosen;
        }

        IsBusy = true;
        try
        {
            var (result, change) = await _events.SaveOccurrenceAsync(_occurrence, edited, scope, CancellationToken.None);
            if (!result.Saved)
            {
                ErrorText = _localizer[$"event.problem.{result.Problem}"];
                return;
            }

            Change = change;
            Saved = result.Event;
            Close();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!CanDelete || IsBusy)
        {
            return;
        }

        var scope = EditScope.WholeSeries;
        if (_occurrence.IsPartOfSeries)
        {
            if (await _host.AskScopeAsync(deleting: true) is not { } chosen)
            {
                return;
            }

            scope = chosen;
        }

        IsBusy = true;
        try
        {
            Change = await _events.DeleteAsync(_occurrence, scope, CancellationToken.None);
            Deleted = Change is not null;
            Close();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => Close();

    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        _closed.TrySetResult();
    }

    private DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, _zone);

    private TimeSlot Slot(int minutes) =>
        new(minutes, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMinutes(minutes).ToString("t", _localizer.Culture));

    /// <summary>The slot of a time; a time between quarters of an hour is added to the list.</summary>
    private TimeSlot SlotFor(int minutes)
    {
        minutes = Math.Clamp(minutes, 0, CalendarLayout.MinutesPerDay - 1);
        if (TimeSlots.FirstOrDefault(s => s.Minutes == minutes) is { } found)
        {
            return found;
        }

        // In the list, so that a list of times can show it as chosen.
        var slot = Slot(minutes);
        var index = 0;
        while (index < TimeSlots.Count && TimeSlots[index].Minutes < minutes)
        {
            index++;
        }

        TimeSlots.Insert(index, slot);
        return slot;
    }

    private string RepeatLabel(RepeatKind kind, DateTimeOffset localStart) => kind switch
    {
        RepeatKind.Weekly => _localizer.Format("event.repeat.Weekly", ("day", localStart.ToString("dddd", _localizer.Culture))),
        RepeatKind.Monthly => _localizer.Format("event.repeat.Monthly", ("day", localStart.Day.ToString(_localizer.Culture))),
        RepeatKind.Yearly => _localizer.Format("event.repeat.Yearly", ("date", localStart.ToString(_localizer.Culture.DateTimeFormat.MonthDayPattern, _localizer.Culture))),
        _ => _localizer[$"event.repeat.{kind}"],
    };

    private string ReminderLabel(int minutes) => minutes switch
    {
        < 0 => _localizer["event.reminder.none"],
        0 => _localizer["event.reminder.atStart"],
        _ when minutes % 10080 == 0 => _localizer.Plural("event.reminder.weeks", minutes / 10080),
        _ when minutes % 1440 == 0 => _localizer.Plural("event.reminder.days", minutes / 1440),
        _ when minutes % 60 == 0 => _localizer.Plural("event.reminder.hours", minutes / 60),
        _ => _localizer.Plural("event.reminder.minutes", minutes),
    };

    private EditorChoice<int> AddReminderOption(int minutes)
    {
        var option = new EditorChoice<int>(minutes, ReminderLabel(minutes));
        ReminderOptions.Add(option);
        return option;
    }
}

/// <summary>A participant in the editor: name or address, and the answer given.</summary>
public sealed partial class AttendeeItemViewModel : ObservableObject
{
    private readonly EventEditorViewModel _owner;
    private readonly Localizer _localizer;

    public AttendeeItemViewModel(Attendee attendee, Localizer localizer, EventEditorViewModel owner)
    {
        ArgumentNullException.ThrowIfNull(attendee);
        ArgumentNullException.ThrowIfNull(localizer);
        _owner = owner;
        _localizer = localizer;
        Attendee = attendee;
        StatusText = localizer[$"event.attendee.status.{attendee.Status}"];
        AvatarBrushKey = Services.DisplayFormat.AvatarBrushKey(attendee.Email);
    }

    public Attendee Attendee { get; }

    /// <summary>The name saved in the contacts of the device (shown only: the invitation leaves without it), else the one of the event, else the address.</summary>
    public string Label => _owner.Recipients?.SavedNameOf(Attendee.Email) ?? (string.IsNullOrWhiteSpace(Attendee.Name) ? Attendee.Email : Attendee.Name);

    public string Address => Label == Attendee.Email ? string.Empty : Attendee.Email;

    public bool HasAddress => Address.Length > 0;

    public string StatusText { get; }

    public bool IsAccepted => Attendee.Status == ParticipationStatus.Accepted;

    public bool IsDeclined => Attendee.Status == ParticipationStatus.Declined;

    public bool IsTentative => Attendee.Status == ParticipationStatus.Tentative;

    public string Initial => Services.DisplayFormat.Initial(Label, _localizer.Culture);

    public string AvatarBrushKey { get; }

    public string RemoveLabel => _localizer.Format("event.attendee.remove", ("name", Label));

    public bool CanRemove => _owner.CanEditAttendees;

    [RelayCommand]
    private void Remove() => _owner.Remove(this);
}

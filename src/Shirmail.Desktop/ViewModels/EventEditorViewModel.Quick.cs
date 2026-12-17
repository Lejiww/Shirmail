// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The quick hands of the editor: a length chosen in one click, the reminder among a row of chips, the place,
/// people and notes added only when wanted, the end on another day only when asked, and the events of the
/// calendar that the chosen time overlaps.
/// </summary>
public sealed partial class EventEditorViewModel
{
    private static readonly int[] DurationMinutes = [15, 30, 45, 60, 90, 120];

    /// <summary>The longest reminder an event accepts (see <see cref="CalendarEvent.Validate"/>).</summary>
    private static readonly int LongestReminder = (int)TimeSpan.FromDays(28).TotalMinutes;

    /// <summary>The reminders chosen, in minutes before the start: as many as wanted, none at all included.</summary>
    private readonly SortedSet<int> _reminders = [];

    private ObservableCollection<EditorChip>? _durationChips;
    private ObservableCollection<EditorChip>? _reminderChips;
    private bool? _showLocation;
    private bool? _showNotes;
    private bool? _showPeople;
    private bool? _endsAnotherDay;

    /// <summary>The events already in the calendar, to say which ones the chosen time overlaps.</summary>
    public IReadOnlyList<EventOccurrence> Others { get; init; } = [];

    /// <summary>Calendars shown as pills on the header up to this number; more go in a list.</summary>
    public const int MostCalendarPills = 4;

    public bool UseCalendarPills => CanChangeCalendar && Calendars.Count <= MostCalendarPills;

    public bool UseCalendarList => CanChangeCalendar && Calendars.Count > MostCalendarPills;

    /// <summary>Lengths offered in one click; the one in use is marked.</summary>
    public ObservableCollection<EditorChip> DurationChips => _durationChips ??= NewDurationChips();

    /// <summary>The reminders offered, each a chip with a short name; the one in use is marked.</summary>
    public ObservableCollection<EditorChip> ReminderChips => _reminderChips ??= NewReminderChips();

    /// <summary>"Duration: 1 h 30", under the times of an event that is not all day.</summary>
    public string DurationText => !IsAllDay && Range() is { } range && range.End > range.Start
        ? _localizer.Format("event.duration", ("duration", Length(range.End - range.Start)))
        : string.Empty;

    public bool HasDurationText => DurationText.Length > 0;

    /// <summary>The end date is shown when the event ends another day, or when asked for.</summary>
    public bool ShowEndDate => EndsAnotherDay || (StartDate is { } start && EndDate is { } end && end.Date != start.Date);

    public bool EndsAnotherDay
    {
        get => _endsAnotherDay ??= false;
        set
        {
            if (SetProperty(ref _endsAnotherDay, value))
            {
                OnPropertyChanged(nameof(ShowEndDate));
                OnPropertyChanged(nameof(CanEndAnotherDay));
            }
        }
    }

    public bool CanEndAnotherDay => IsEditable && !ShowEndDate;

    public bool ShowLocation
    {
        get => _showLocation ??= Location.Length > 0;
        private set => SetDetail(ref _showLocation, value, nameof(ShowLocation));
    }

    public bool ShowNotes
    {
        get => _showNotes ??= Description.Length > 0;
        private set => SetDetail(ref _showNotes, value, nameof(ShowNotes));
    }

    public bool ShowPeople
    {
        get => _showPeople ??= Attendees.Count > 0 || HasOrganizerText;
        private set => SetDetail(ref _showPeople, value, nameof(ShowPeople));
    }

    public bool CanAddLocation => IsEditable && !ShowLocation;

    public bool CanAddNotes => IsEditable && !ShowNotes;

    public bool CanAddPeople => CanEditAttendees && !ShowPeople;

    /// <summary>Some detail can still be added: the row of "add" buttons shows.</summary>
    public bool CanAddDetails => CanAddLocation || CanAddNotes || CanAddPeople;

    /// <summary>"Overlaps “Stand-up” · 9:00 AM", or how many events it overlaps.</summary>
    public string ConflictText
    {
        get
        {
            if (IsAllDay || Range() is not { } range || range.End <= range.Start)
            {
                return string.Empty;
            }

            var overlapping = Others
                .Where(o => !o.Event.IsAllDay && o.Event.Id != _occurrence.Event.Id && o.Start < range.End && o.End > range.Start)
                .OrderBy(o => o.Start)
                .ToList();
            return overlapping.Count switch
            {
                0 => string.Empty,
                1 => _localizer.Format("event.conflict.one",
                    ("title", overlapping[0].Event.Title.Length > 0 ? overlapping[0].Event.Title : _localizer["calendar.noTitle"]),
                    ("time", Local(overlapping[0].Start).ToString("t", _localizer.Culture))),
                _ => _localizer.Plural("event.conflict.many", overlapping.Count),
            };
        }
    }

    public bool HasConflict => ConflictText.Length > 0;

    /// <summary>The end set from the start and the length chosen.</summary>
    [RelayCommand]
    private void SetDuration(EditorChip? chip)
    {
        if (chip is null || !IsEditable)
        {
            return;
        }

        _duration = TimeSpan.FromMinutes(chip.Value);
        KeepLength();
        WhenChanged();
    }

    /// <summary>The reminders chosen, from the earliest to the start.</summary>
    public IReadOnlyCollection<int> Reminders => _reminders;

    /// <summary>A reminder chip adds its reminder, or takes it away; "None" takes them all away.</summary>
    [RelayCommand]
    private void ChooseReminder(EditorChip? chip)
    {
        if (chip is null || !IsEditable)
        {
            return;
        }

        if (chip.Value < 0)
        {
            _reminders.Clear();
        }
        else if (!_reminders.Remove(chip.Value))
        {
            _reminders.Add(chip.Value);
        }

        RemindersChanged();
    }

    /// <summary>How many units before the start, for a reminder of one's own.</summary>
    [ObservableProperty]
    public partial decimal? OwnReminderAmount { get; set; } = 3;

    public IReadOnlyList<EditorChoice<int>> OwnReminderUnits => _ownReminderUnits ??=
    [
        new(1, _localizer["event.reminder.unit.minutes"]),
        new(60, _localizer["event.reminder.unit.hours"]),
        new(1440, _localizer["event.reminder.unit.days"]),
        new(10080, _localizer["event.reminder.unit.weeks"]),
    ];

    [ObservableProperty]
    public partial EditorChoice<int>? OwnReminderUnit { get; set; }

    /// <summary>The field of a reminder of one's own is open.</summary>
    [ObservableProperty]
    public partial bool IsAddingReminder { get; set; }

    [RelayCommand]
    private void StartOwnReminder()
    {
        OwnReminderUnit ??= OwnReminderUnits[2];
        IsAddingReminder = true;
    }

    /// <summary>Adds the reminder of one's own: its chip joins the others, chosen.</summary>
    [RelayCommand]
    private void AddOwnReminder()
    {
        var unit = (OwnReminderUnit ?? OwnReminderUnits[0]).Value;
        var amount = (int)Math.Round(OwnReminderAmount ?? 0);
        var minutes = (long)amount * unit;
        if (amount < 1 || minutes > LongestReminder)
        {
            ErrorText = _localizer["event.problem.ReminderOutOfRange"];
            return;
        }

        var value = (int)minutes;
        if (!ReminderOptions.Any(o => o.Value == value))
        {
            AddReminderOption(value);
        }

        if (_reminderChips is { } chips && chips.All(c => c.Value != value))
        {
            var chip = new EditorChip(value, ShortReminder(value));
            var at = chips.Count(c => c.Value < value);
            chips.Insert(at, chip);
        }

        _reminders.Add(value);
        ErrorText = string.Empty;
        IsAddingReminder = false;
        RemindersChanged();
    }

    [RelayCommand]
    private void CancelOwnReminder() => IsAddingReminder = false;

    /// <summary>"Microsoft keeps one reminder only" when more are chosen for one of its calendars.</summary>
    public string ReminderLimitText => SelectedCalendar?.Calendar.Source switch
    {
        CalendarSource.Microsoft when _reminders.Count > 1 => _localizer["event.reminder.limit.microsoft"],
        CalendarSource.Google when _reminders.Count > GoogleReminders => _localizer.Format("event.reminder.limit.google", ("count", GoogleReminders)),
        _ => string.Empty,
    };

    public bool HasReminderLimit => ReminderLimitText.Length > 0;

    /// <summary>Reminders a Google calendar keeps for one event.</summary>
    private const int GoogleReminders = 5;

    private IReadOnlyList<EditorChoice<int>>? _ownReminderUnits;

    private void RemindersChanged()
    {
        MarkReminder();
        OnPropertyChanged(nameof(Reminders));
        OnPropertyChanged(nameof(ReminderLimitText));
        OnPropertyChanged(nameof(HasReminderLimit));
    }

    partial void OnSelectedCalendarChanged(CalendarItemViewModel? value)
    {
        OnPropertyChanged(nameof(ReminderLimitText));
        OnPropertyChanged(nameof(HasReminderLimit));
    }

    [RelayCommand]
    private void AddLocation() => ShowLocation = true;

    [RelayCommand]
    private void AddNotes() => ShowNotes = true;

    [RelayCommand]
    private void AddPeople() => ShowPeople = true;

    /// <summary>Shows the end date; asked again, brings the end back to the day of the start.</summary>
    [RelayCommand]
    private void ToggleEndDate()
    {
        if (ShowEndDate && StartDate is { } start)
        {
            EndsAnotherDay = false;
            EndDate = start;
            if (!IsAllDay && Range() is { } range && range.End <= range.Start)
            {
                _duration = TimeSpan.FromMinutes(30);
                KeepLength();
            }

            WhenChanged();
            return;
        }

        EndsAnotherDay = true;
    }

    partial void OnLocationChanged(string value)
    {
        if (value.Length > 0)
        {
            ShowLocation = true;
        }

        UpdateLinks();
    }

    partial void OnDescriptionChanged(string value)
    {
        if (value.Length > 0)
        {
            ShowNotes = true;
        }

        UpdateLinks();
    }

    /// <summary>The times changed: the length, the end date, the overlaps and the marked length follow.</summary>
    private void WhenChanged()
    {
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(HasDurationText));
        OnPropertyChanged(nameof(ShowEndDate));
        OnPropertyChanged(nameof(CanEndAnotherDay));
        OnPropertyChanged(nameof(ConflictText));
        OnPropertyChanged(nameof(HasConflict));
        MarkDuration();
    }

    private void SetDetail(ref bool? field, bool value, string name)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
        OnPropertyChanged(nameof(CanAddLocation));
        OnPropertyChanged(nameof(CanAddNotes));
        OnPropertyChanged(nameof(CanAddPeople));
        OnPropertyChanged(nameof(CanAddDetails));
    }

    /// <summary>The start and end as filled in, or null while a piece is missing.</summary>
    private (DateTimeOffset Start, DateTimeOffset End)? Range()
    {
        if (StartDate is not { } startDate || EndDate is not { } endDate || StartTime is not { } startTime || EndTime is not { } endTime)
        {
            return null;
        }

        return (CalendarLayout.At(DateOnly.FromDateTime(startDate), startTime.Minutes, _zone),
            CalendarLayout.At(DateOnly.FromDateTime(endDate), endTime.Minutes, _zone));
    }

    private ObservableCollection<EditorChip> NewDurationChips()
    {
        var chips = new ObservableCollection<EditorChip>(DurationMinutes.Select(m => new EditorChip(m, Length(TimeSpan.FromMinutes(m)))));
        _durationChips = chips;
        MarkDuration();
        return chips;
    }

    private ObservableCollection<EditorChip> NewReminderChips()
    {
        var chips = new ObservableCollection<EditorChip>(ReminderOptions.Select(o => new EditorChip(o.Value, ShortReminder(o.Value))));
        _reminderChips = chips;
        MarkReminder();
        return chips;
    }

    private void MarkDuration()
    {
        if (_durationChips is null)
        {
            return;
        }

        var minutes = !IsAllDay && Range() is { } range ? (int)(range.End - range.Start).TotalMinutes : -1;
        foreach (var chip in _durationChips)
        {
            chip.IsSelected = chip.Value == minutes;
        }
    }

    private void MarkReminder()
    {
        if (_reminderChips is null)
        {
            return;
        }

        foreach (var chip in _reminderChips)
        {
            chip.IsSelected = chip.Value < 0 ? _reminders.Count == 0 : _reminders.Contains(chip.Value);
        }
    }

    /// <summary>"15 min", "1 h", "1 h 30".</summary>
    private string Length(TimeSpan length)
    {
        var minutes = (int)Math.Round(Math.Max(length.TotalMinutes, 0));
        var (days, hours, rest) = (minutes / 1440, minutes % 1440 / 60, minutes % 60);
        if (days > 0 && hours == 0 && rest == 0)
        {
            return _localizer.Plural("event.chip.days", days);
        }

        hours += days * 24;
        return hours == 0 ? _localizer.Format("calendar.duration.minutes", ("minutes", rest))
            : rest == 0 ? _localizer.Format("calendar.duration.hours", ("hours", hours))
            : _localizer.Format("calendar.duration.hoursMinutes", ("hours", hours), ("minutes", rest.ToString("00", _localizer.Culture)));
    }

    /// <summary>The short name of a reminder on its chip: "None", "At start", "15 min", "1 day", "1 week".</summary>
    private string ShortReminder(int minutes) => minutes switch
    {
        < 0 => _localizer["event.chip.none"],
        0 => _localizer["event.chip.atStart"],
        _ when minutes % 10080 == 0 => _localizer.Plural("event.chip.weeks", minutes / 10080),
        _ => Length(TimeSpan.FromMinutes(minutes)),
    };
}

/// <summary>A choice of the editor shown as a chip: its value, its short name, and whether it is the one in use.</summary>
public sealed partial class EditorChip(int value, string text) : ObservableObject
{
    public int Value { get; } = value;

    public string Text { get; } = text;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// The month as a phone shows it: one day chosen in the grid, its programme below as a timeline (the free time
/// between two events, the one going on, the next one), and the grid folded down to the chosen week on demand.
/// </summary>
public sealed partial class CalendarViewModel
{
    /// <summary>A free time shorter than this between two events is not worth a line of its own.</summary>
    public static readonly TimeSpan ShortestFreeTime = TimeSpan.FromMinutes(60);

    /// <summary>Width given to the load bar of a day, shared between its events.</summary>
    private const double LoadBarWidth = 24;

    /// <summary>Events shown on the load bar of a day; more make it full.</summary>
    private const int LoadBarSegments = 4;

    private IReadOnlyList<EventOccurrence> _occurrences = [];

    /// <summary>The day whose programme is shown under the month.</summary>
    [ObservableProperty]
    public partial DateOnly SelectedDate { get; set; }

    /// <summary>The month folded down to the week of the chosen day, to give its programme the room.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FoldIcon))]
    public partial bool IsMonthFolded { get; set; }

    public string FoldIcon => IsMonthFolded ? "Expand" : "Collapse";

    /// <summary>The programme of the chosen day: its events in order, with the free time between them.</summary>
    public ObservableCollection<CalendarAgendaEntryViewModel> Agenda { get; } = [];

    [ObservableProperty]
    public partial string AgendaTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AgendaSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasAgenda { get; set; }

    /// <summary>Chooses a day of the month; a day of the next or previous month turns the page.</summary>
    [RelayCommand]
    private Task SelectDateAsync(DateOnly date)
    {
        SelectedDate = date;
        if (Mode == CalendarPeriod.Month && (date.Year != Anchor.Year || date.Month != Anchor.Month))
        {
            Anchor = date;
            return RefreshAsync(CancellationToken.None);
        }

        ShowSelectedDay();
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void ToggleMonthFold()
    {
        IsMonthFolded = !IsMonthFolded;
        ShowSelectedDay();
    }

    /// <summary>A new event on the chosen day: at the next half hour today, at 9 o'clock on another day.</summary>
    [RelayCommand]
    private Task NewEventOnSelectedDayAsync()
    {
        var date = SelectedDate;
        var now = LocalTime(_time.GetUtcNow());
        var minutes = date == Today ? ((int)now.TimeOfDay.TotalMinutes / 30 + 1) * 30 : 9 * 60;
        var start = At(date, Math.Min(minutes, CalendarLayout.MinutesPerDay - 30));
        return CreateAsync(start, start.AddMinutes(30), allDay: false);
    }

    /// <summary>Keeps the chosen day in the month shown: today when it is there, else the first of the month.</summary>
    private void KeepSelectedDateInMonth(DateOnly today)
    {
        if (SelectedDate.Year == Anchor.Year && SelectedDate.Month == Anchor.Month)
        {
            return;
        }

        SelectedDate = today.Year == Anchor.Year && today.Month == Anchor.Month ? today : new DateOnly(Anchor.Year, Anchor.Month, 1);
    }

    /// <summary>The load bar of a month day: one segment per event, in the colour of its calendar.</summary>
    private void FillLoad(CalendarDayViewModel cell, IReadOnlyList<EventOccurrence> items)
    {
        var shown = items.Take(LoadBarSegments).ToList();
        if (shown.Count == 0)
        {
            return;
        }

        var width = (LoadBarWidth - (shown.Count - 1) * 2) / shown.Count;
        foreach (var occurrence in shown)
        {
            cell.Load.Add(new CalendarLoadSegment(ColorKeyOf(occurrence), width));
        }
    }

    private string ColorKeyOf(EventOccurrence occurrence)
    {
        var color = _shownCalendars.TryGetValue(occurrence.Event.CalendarId, out var shown) ? shown.Info.Color : 0;
        return $"Brush.Avatar.{Math.Abs(color) % DisplayFormat.AvatarPaletteSize}";
    }

    /// <summary>Marks the chosen day in the grid, folds the weeks and lays out its programme.</summary>
    private void ShowSelectedDay()
    {
        foreach (var week in Weeks)
        {
            var holds = false;
            foreach (var day in week.Days)
            {
                day.IsSelectedDay = day.Date == SelectedDate;
                holds |= day.IsSelectedDay;
            }

            week.IsShown = !IsMonthFolded || holds;
        }

        var culture = _localizer.Culture;
        var date = SelectedDate;
        var weekday = date.ToString("dddd", culture);
        AgendaTitle = _localizer.Format("calendar.agenda.title",
            ("weekday", weekday.Length > 0 ? char.ToUpper(weekday[0], culture) + weekday[1..] : weekday),
            ("date", date.ToString(culture.DateTimeFormat.MonthDayPattern, culture)));

        Agenda.Clear();
        var dayStart = At(date, 0);
        var dayEnd = At(date.AddDays(1), 0);
        var items = _occurrences.Where(o => IsWholeDay(o) ? OnDate(o, date) : o.Start < dayEnd && o.End > dayStart)
            .OrderBy(o => IsWholeDay(o) ? 0 : 1).ThenBy(o => o.Start).ThenBy(o => o.End).ToList();
        HasAgenda = items.Count > 0;
        AgendaSummary = items.Count == 0
            ? _localizer["calendar.agenda.empty"]
            : _localizer.Plural("calendar.agenda.count", items.Count);

        var now = _time.GetUtcNow();
        var isToday = date == Today;
        var nextFound = false;
        DateTimeOffset? lastEnd = null;
        foreach (var occurrence in items)
        {
            var block = Block(occurrence, date, 0, 0, 0, selectedKey: null);
            if (IsWholeDay(occurrence))
            {
                Agenda.Add(new CalendarAgendaEntryViewModel(block) { StartText = _localizer["calendar.allDay"], IsAllDay = true });
                continue;
            }

            var start = occurrence.Start < dayStart ? dayStart : occurrence.Start;
            var end = occurrence.End > dayEnd ? dayEnd : occurrence.End;
            if (lastEnd is { } previous && start - previous >= ShortestFreeTime)
            {
                Agenda.Add(CalendarAgendaEntryViewModel.Free(_localizer.Format("calendar.agenda.free", ("duration", Duration(start - previous)))));
            }

            lastEnd = lastEnd is { } known && known > end ? known : end;
            var entry = new CalendarAgendaEntryViewModel(block)
            {
                StartText = occurrence.Start < dayStart ? _localizer["calendar.agenda.continued"] : LocalTime(start).ToString("t", culture),
                EndText = occurrence.End > dayEnd ? string.Empty : LocalTime(end).ToString("t", culture),
                IsPast = isToday && occurrence.End <= now,
            };
            if (isToday && occurrence.Start <= now && occurrence.End > now)
            {
                entry.StatusText = _localizer["calendar.agenda.now"];
                entry.IsNow = true;
            }
            else if (isToday && !nextFound && occurrence.Start > now)
            {
                nextFound = true;
                entry.StatusText = _localizer.Format("calendar.agenda.in", ("duration", Duration(occurrence.Start - now)));
            }

            Agenda.Add(entry);
        }
    }

    /// <summary>A length in hours and minutes, rounded to the minute: "2 h 30", "45 min".</summary>
    private string Duration(TimeSpan length)
    {
        var minutes = (int)Math.Round(Math.Max(length.TotalMinutes, 1));
        var (hours, rest) = (minutes / 60, minutes % 60);
        return hours == 0 ? _localizer.Format("calendar.duration.minutes", ("minutes", rest))
            : rest == 0 ? _localizer.Format("calendar.duration.hours", ("hours", hours))
            : _localizer.Format("calendar.duration.hoursMinutes", ("hours", hours), ("minutes", rest.ToString("00", _localizer.Culture)));
    }
}

/// <summary>A segment of the load bar of a month day.</summary>
public sealed record CalendarLoadSegment(string ColorKey, double Width);

/// <summary>A line of the programme of a day: an event, or the free time between two events.</summary>
public sealed partial class CalendarAgendaEntryViewModel : ObservableObject
{
    public CalendarAgendaEntryViewModel(CalendarEventBlockViewModel? block) => Event = block;

    public static CalendarAgendaEntryViewModel Free(string text) => new(null) { FreeText = text };

    public CalendarEventBlockViewModel? Event { get; }

    public bool IsEvent => Event is not null;

    public bool IsFree => Event is null;

    public string FreeText { get; private init; } = string.Empty;

    public string StartText { get; init; } = string.Empty;

    public string EndText { get; init; } = string.Empty;

    public bool HasEnd => EndText.Length > 0;

    public bool IsAllDay { get; init; }

    public bool IsPast { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string StatusText { get; set; } = string.Empty;

    public bool HasStatus => StatusText.Length > 0;

    [ObservableProperty]
    public partial bool IsNow { get; set; }
}

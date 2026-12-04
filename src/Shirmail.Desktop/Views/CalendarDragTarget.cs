// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>What a drag in the calendar does.</summary>
internal enum CalendarDragKind
{
    /// <summary>An event moved in the time grid.</summary>
    Move,

    /// <summary>An event's end dragged in the time grid.</summary>
    Resize,

    /// <summary>Free time dragged over: a new event.</summary>
    Create,

    /// <summary>An event moved to another day of the month (or of the all-day row).</summary>
    MoveInMonth,
}

/// <summary>
/// Where a dragged event goes, from where the drag started and where the pointer is: snapped to the quarter of an hour,
/// at least a quarter of an hour long. Pure: the calendar's time zone comes in through <paramref name="at"/> and
/// <paramref name="localParts"/>.
/// </summary>
internal static class CalendarDragTarget
{
    /// <param name="kind">What the drag does.</param>
    /// <param name="day">Day the drag started on.</param>
    /// <param name="minute">Minute of that day the drag started at.</param>
    /// <param name="targetDay">Day under the pointer.</param>
    /// <param name="targetMinute">Minute of that day under the pointer.</param>
    /// <param name="occurrence">The event dragged (start and end); unused when creating.</param>
    /// <param name="at">The instant of a local date and minute of the day.</param>
    /// <param name="localParts">The local date and minute of the day of an instant.</param>
    public static (DateTimeOffset Start, DateTimeOffset End) Compute(
        CalendarDragKind kind,
        DateOnly day,
        int minute,
        DateOnly targetDay,
        int targetMinute,
        (DateTimeOffset Start, DateTimeOffset End) occurrence,
        Func<DateOnly, int, DateTimeOffset> at,
        Func<DateTimeOffset, (DateOnly Date, int Minutes)> localParts)
    {
        ArgumentNullException.ThrowIfNull(at);
        ArgumentNullException.ThrowIfNull(localParts);
        var days = targetDay.DayNumber - day.DayNumber;
        switch (kind)
        {
            case CalendarDragKind.MoveInMonth:
            case CalendarDragKind.Move:
            {
                // Local date and time kept, moved by whole days and snapped minutes: right across daylight saving changes.
                var delta = kind == CalendarDragKind.Move ? CalendarLayout.Snap(targetMinute - minute) : 0;
                var (date, minutes) = localParts(occurrence.Start);
                var start = at(date.AddDays(days), minutes + delta);
                return (start, start + (occurrence.End - occurrence.Start));
            }

            case CalendarDragKind.Resize:
            {
                var end = at(targetDay, CalendarLayout.Snap(targetMinute));
                var shortest = occurrence.Start.AddMinutes(CalendarLayout.SnapMinutes);
                return (occurrence.Start, end < shortest ? shortest : end);
            }

            default:
            {
                var first = Math.Min(minute, CalendarLayout.Snap(targetMinute));
                var last = Math.Max(minute + CalendarLayout.SnapMinutes, CalendarLayout.Snap(targetMinute));
                return (at(day, first), at(day, last));
            }
        }
    }
}

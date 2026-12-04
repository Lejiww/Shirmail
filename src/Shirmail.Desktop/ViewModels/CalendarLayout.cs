// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.ViewModels;

/// <summary>What the calendar shows at once.</summary>
public enum CalendarPeriod
{
    Day,
    WorkWeek,
    Week,
    Month,
}

/// <summary>Pure placement rules of the calendar views.</summary>
internal static class CalendarLayout
{
    public const int MinutesPerDay = 24 * 60;

    /// <summary>Smallest height given to an event, in minutes, so that its title stays readable.</summary>
    public const int MinVisibleMinutes = 22;

    /// <summary>Step of moving and resizing with the mouse or the keyboard.</summary>
    public const int SnapMinutes = 15;

    /// <summary>
    /// Columns of events that overlap in one day: each event gets the first free column of its group of
    /// overlapping events, and the number of columns of that group. <paramref name="items"/> are sorted by start.
    /// </summary>
    public static (int Column, int Columns)[] Arrange(IReadOnlyList<(int Start, int End)> items)
    {
        var result = new (int Column, int Columns)[items.Count];
        var group = new List<int>();
        var columnEnds = new List<int>();
        var groupEnd = int.MinValue;

        void Close()
        {
            foreach (var index in group)
            {
                result[index].Columns = columnEnds.Count;
            }

            group.Clear();
            columnEnds.Clear();
        }

        for (var i = 0; i < items.Count; i++)
        {
            var (start, rawEnd) = items[i];
            var end = Math.Max(rawEnd, start + MinVisibleMinutes);
            if (start >= groupEnd)
            {
                Close();
                groupEnd = int.MinValue;
            }

            var column = columnEnds.FindIndex(e => e <= start);
            if (column < 0)
            {
                column = columnEnds.Count;
                columnEnds.Add(end);
            }
            else
            {
                columnEnds[column] = end;
            }

            result[i].Column = column;
            group.Add(i);
            groupEnd = Math.Max(groupEnd, end);
        }

        Close();
        return result;
    }

    /// <summary>First day shown and number of days, for a mode around <paramref name="anchor"/>.</summary>
    public static (DateOnly First, int Days) Range(CalendarPeriod mode, DateOnly anchor, DayOfWeek firstDayOfWeek) => mode switch
    {
        CalendarPeriod.Day => (anchor, 1),
        CalendarPeriod.WorkWeek => (StartOfWeek(anchor, DayOfWeek.Monday), 5),
        CalendarPeriod.Week => (StartOfWeek(anchor, firstDayOfWeek), 7),
        _ => (StartOfWeek(new DateOnly(anchor.Year, anchor.Month, 1), firstDayOfWeek), 42),
    };

    public static DateOnly StartOfWeek(DateOnly date, DayOfWeek first) => date.AddDays(-(((int)date.DayOfWeek - (int)first + 7) % 7));

    /// <summary>The anchor after Previous (-1) or Next (+1).</summary>
    public static DateOnly Step(CalendarPeriod mode, DateOnly anchor, int direction) => mode switch
    {
        CalendarPeriod.Day => anchor.AddDays(direction),
        CalendarPeriod.Month => anchor.AddMonths(direction),
        _ => anchor.AddDays(7 * direction),
    };

    /// <summary>Rounds minutes to the nearest step.</summary>
    public static int Snap(double minutes) => (int)Math.Round(minutes / SnapMinutes, MidpointRounding.AwayFromZero) * SnapMinutes;

    /// <summary>The instant of a local date and time in <paramref name="zone"/> (the first one, when clocks go back).</summary>
    public static DateTimeOffset At(DateOnly date, int minutes, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue).AddMinutes(minutes);
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1); // skipped by the change to summer time
        }

        var offsets = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local) : [zone.GetUtcOffset(local)];
        return new DateTimeOffset(local, offsets.Max());
    }

    /// <summary>Midnight UTC of a date: how whole-day events are stored.</summary>
    public static DateTimeOffset DateInstant(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}

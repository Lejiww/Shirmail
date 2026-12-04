// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Calendar;

namespace Shirmail.Application.Calendar;

/// <summary>Calendars and events kept on this computer (local calendars, and the copy of server calendars).</summary>
public interface ICalendarStore
{
    /// <summary>Every calendar, in the user's order.</summary>
    Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken);

    /// <summary>Inserts (at the end of the list) or updates; returns the calendar with its identifier.</summary>
    Task<CalendarInfo> SaveCalendarAsync(CalendarInfo calendar, CancellationToken cancellationToken);

    /// <summary>Deletes a calendar and all its events.</summary>
    Task DeleteCalendarAsync(CalendarId id, CancellationToken cancellationToken);

    /// <summary>
    /// The events of <paramref name="calendars"/> that may have an occurrence between <paramref name="rangeStart"/> and
    /// <paramref name="rangeEnd"/>: single events overlapping that time, and every series with its changed occurrences.
    /// </summary>
    Task<IReadOnlyList<CalendarEvent>> ListEventsAsync(IReadOnlyCollection<CalendarId> calendars, DateTimeOffset rangeStart, DateTimeOffset rangeEnd, CancellationToken cancellationToken);

    Task<CalendarEvent?> GetEventAsync(CalendarEventId id, CancellationToken cancellationToken);

    /// <summary>The series (or single event) and its changed occurrences sharing <paramref name="uid"/> in a calendar.</summary>
    Task<IReadOnlyList<CalendarEvent>> ListByUidAsync(CalendarId calendar, string uid, CancellationToken cancellationToken);

    /// <summary>Inserts or updates; returns the event with its identifier.</summary>
    Task<CalendarEvent> SaveEventAsync(CalendarEvent item, CancellationToken cancellationToken);

    Task DeleteEventAsync(CalendarEventId id, CancellationToken cancellationToken);
}

/// <summary>Computes the dates of a series (iCalendar recurrence rules, with their time zone).</summary>
public interface IRecurrenceExpander
{
    /// <summary>
    /// Starts of the occurrences of <paramref name="series"/> that overlap [<paramref name="rangeStart"/>, <paramref name="rangeEnd"/>),
    /// in order, without the removed ones (EXDATE).
    /// </summary>
    IReadOnlyList<DateTimeOffset> Occurrences(CalendarEvent series, DateTimeOffset rangeStart, DateTimeOffset rangeEnd);

    /// <summary>Whether <paramref name="rule"/> is a recurrence rule that can be computed.</summary>
    bool IsValid(string rule);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Calendar;

namespace Shirmail.Application.Calendar;

/// <summary>What an iCalendar object asks (iTIP, RFC 5546).</summary>
public enum ItipMethod
{
    /// <summary>Just an event (an .ics file, no answer expected).</summary>
    Publish,

    /// <summary>An invitation, or the update of a meeting.</summary>
    Request,

    /// <summary>A participant's answer to the organizer.</summary>
    Reply,

    /// <summary>The meeting (or one of its dates) is cancelled.</summary>
    Cancel,

    /// <summary>A participant proposes another time or place to the organizer.</summary>
    Counter,

    /// <summary>
    /// Not a message: the object as stored on a calendar server (no METHOD, reminders included, and the server
    /// asked not to send invitations itself, Shirmail sends them by e-mail for every provider).
    /// </summary>
    Store,
}

/// <summary>An iCalendar object read from a message or a file: its method and its events (series first).</summary>
public sealed record ItipMessage(ItipMethod Method, IReadOnlyList<CalendarEvent> Events)
{
    /// <summary>The series, or the single event, or the first date sent alone.</summary>
    public CalendarEvent? Main => Events.FirstOrDefault(e => e.RecurrenceId is null) ?? Events.FirstOrDefault();
}

/// <summary>Reads and writes iCalendar (RFC 5545), the format of invitations and of calendar servers.</summary>
public interface ICalendarCodec
{
    /// <summary>
    /// The iCalendar text of <paramref name="events"/> (a series with its changed dates, or one event) for
    /// <paramref name="method"/>, with the time zones they use. Reminders are left out of messages (they are the
    /// user's own) and kept in <see cref="ItipMethod.Store"/>.
    /// </summary>
    string Write(ItipMethod method, IReadOnlyList<CalendarEvent> events);

    /// <summary>
    /// Reads iCalendar text; the events get <paramref name="calendar"/> and no local identifier. Null when the
    /// text is not iCalendar or has no event. Never throws on bad input.
    /// </summary>
    ItipMessage? Read(string text, CalendarId calendar);

    /// <summary>
    /// Reads an .ics file, which may hold a whole calendar (many more events than a message): as <see cref="Read"/>,
    /// within the larger bounds of a file.
    /// </summary>
    ItipMessage? ReadFile(string text, CalendarId calendar);
}

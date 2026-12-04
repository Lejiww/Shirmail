// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Domain.Calendar;

/// <summary>Local identifier of a calendar.</summary>
public readonly record struct CalendarId(long Value);

/// <summary>Local identifier of a stored event (a series, or one changed occurrence of a series).</summary>
public readonly record struct CalendarEventId(long Value)
{
    public bool IsNew => Value == 0;
}

/// <summary>Where a calendar lives.</summary>
public enum CalendarSource
{
    /// <summary>On this computer only (accounts whose provider has no calendar, or no account at all).</summary>
    Local,

    CalDav,
    Google,
    Microsoft,
}

/// <summary>A calendar: a named, coloured set of events, of an account or of this computer.</summary>
public sealed record CalendarInfo(CalendarId Id, AccountId? AccountId, string Name, CalendarSource Source)
{
    /// <summary>Colour slot of the theme palette.</summary>
    public int Color { get; init; }

    /// <summary>The colour slot of the <paramref name="index"/>-th calendar: the slots of accounts, taken in turn.</summary>
    public static int ColorSlot(int index) => ((index % Account.ColorCount) + Account.ColorCount) % Account.ColorCount;

    public bool IsVisible { get; init; } = true;

    public bool IsReadOnly { get; init; }

    public int Position { get; init; }

    /// <summary>The calendar on its server, or null for a calendar of this computer.</summary>
    public Uri? RemoteUrl { get; init; }

    /// <summary>The server's tag of the state last read (unchanged: nothing to download).</summary>
    public string? RemoteTag { get; init; }

    public bool IsRemote => RemoteUrl is not null;
}

/// <summary>Whether the user is busy during an event.</summary>
public enum EventStatus
{
    Confirmed,
    Tentative,
    Cancelled,
}

/// <summary>
/// An event, or a series of events (<see cref="RecurrenceRule"/>), or one changed occurrence of a series
/// (<see cref="RecurrenceId"/>: the original start of that occurrence, same <see cref="Uid"/> as the series).
/// </summary>
/// <remarks>
/// Times are instants. A whole-day event starts at midnight UTC of its first day and ends at midnight UTC
/// of the day after its last day: its dates do not move with the time zone.
/// </remarks>
public sealed record CalendarEvent
{
    public const int MaxTitleLength = 500;

    public CalendarEventId Id { get; init; }

    public required CalendarId CalendarId { get; init; }

    /// <summary>The iCalendar UID: the same in every copy of the event (servers, invitations).</summary>
    public required string Uid { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Location { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public required DateTimeOffset Start { get; init; }

    public required DateTimeOffset End { get; init; }

    public bool IsAllDay { get; init; }

    /// <summary>IANA time zone of the times (recurrences follow its daylight saving changes).</summary>
    public string TimeZone { get; init; } = "UTC";

    /// <summary>iCalendar RRULE value (without the "RRULE:" prefix), or null for a single event.</summary>
    public string? RecurrenceRule { get; init; }

    /// <summary>Starts of the occurrences removed from the series (EXDATE).</summary>
    public IReadOnlyList<DateTimeOffset> ExceptionDates { get; init; } = [];

    /// <summary>For one changed occurrence of a series: the start it had in the series.</summary>
    public DateTimeOffset? RecurrenceId { get; init; }

    /// <summary>Reminders, as time before the start.</summary>
    public IReadOnlyList<TimeSpan> Reminders { get; init; } = [];

    public EventStatus Status { get; init; } = EventStatus.Confirmed;

    /// <summary>Organizer of a meeting (null: an event of the user alone).</summary>
    public Attendee? Organizer { get; init; }

    public IReadOnlyList<Attendee> Attendees { get; init; } = [];

    /// <summary>iCalendar SEQUENCE: raised at every significant change of a meeting.</summary>
    public int Sequence { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public bool IsRecurring => RecurrenceRule is not null;

    public bool IsMeeting => Attendees.Count > 0;

    public TimeSpan Duration => End - Start;

    /// <summary>Why this event cannot be saved as it is, or <see cref="EventProblem.None"/>.</summary>
    public EventProblem Validate()
    {
        if (string.IsNullOrWhiteSpace(Uid))
        {
            return EventProblem.UidMissing;
        }

        if (Title.Length > MaxTitleLength)
        {
            return EventProblem.TitleTooLong;
        }

        if (End <= Start)
        {
            return EventProblem.EndBeforeStart;
        }

        if (IsAllDay && (Start.Offset != TimeSpan.Zero || Start.TimeOfDay != TimeSpan.Zero || End.TimeOfDay != TimeSpan.Zero || End.Offset != TimeSpan.Zero))
        {
            return EventProblem.AllDayNotOnDates;
        }

        return Reminders.Any(r => r < TimeSpan.Zero || r > TimeSpan.FromDays(28)) ? EventProblem.ReminderOutOfRange : EventProblem.None;
    }

    /// <summary>
    /// Whether the participants see a difference with <paramref name="other"/>: what, when, where, repetition,
    /// status or who is invited. A reminder or a calendar changed here concerns the user alone.
    /// </summary>
    public bool ChangedForParticipants(CalendarEvent other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Title != other.Title || Location != other.Location || Description != other.Description
            || Start != other.Start || End != other.End || IsAllDay != other.IsAllDay || RecurrenceRule != other.RecurrenceRule
            || Status != other.Status || !ExceptionDates.Order().SequenceEqual(other.ExceptionDates.Order())
            || !Attendees.Select(a => a.Email.ToUpperInvariant()).Order(StringComparer.Ordinal).SequenceEqual(other.Attendees.Select(a => a.Email.ToUpperInvariant()).Order(StringComparer.Ordinal));
    }

    /// <summary>A new unique iCalendar UID.</summary>
    public static string NewUid() => $"{Guid.NewGuid():N}@shirmail";
}

/// <summary>Why an event cannot be saved; the presentation layer says it in the user's language.</summary>
public enum EventProblem
{
    None,
    UidMissing,
    TitleTooLong,
    EndBeforeStart,
    AllDayNotOnDates,
    ReminderOutOfRange,
    CalendarReadOnly,
    CalendarMissing,
    RecurrenceInvalid,
}

/// <summary>Answer of a participant to a meeting (iCalendar PARTSTAT).</summary>
public enum ParticipationStatus
{
    NeedsAction,
    Accepted,
    Tentative,
    Declined,
    Delegated,
}

/// <summary>Whether a participant must come.</summary>
public enum AttendeeRole
{
    Required,
    Optional,
    Chair,
    NonParticipant,
}

/// <summary>A participant of a meeting, or its organizer.</summary>
public sealed record Attendee(string Email, string Name)
{
    public ParticipationStatus Status { get; init; } = ParticipationStatus.NeedsAction;

    public AttendeeRole Role { get; init; } = AttendeeRole.Required;

    /// <summary>The organizer asks for an answer (RSVP).</summary>
    public bool ResponseRequested { get; init; } = true;

    public bool Is(string email) => string.Equals(Email, email, StringComparison.OrdinalIgnoreCase);
}

/// <summary>One occurrence to show: a single event, or one date of a series.</summary>
public sealed record EventOccurrence(CalendarEvent Event, DateTimeOffset Start, DateTimeOffset End)
{
    /// <summary>For an occurrence of a series: its start in the series (iCalendar RECURRENCE-ID).</summary>
    public DateTimeOffset? RecurrenceId { get; init; }

    public bool IsPartOfSeries => RecurrenceId is not null || Event.RecurrenceId is not null;
}

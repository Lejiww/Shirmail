// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Ical.Net;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;
using Shirmail.Application.Calendar;
using Shirmail.Domain.Calendar;
using IcalAttendee = Ical.Net.DataTypes.Attendee;
using IcalEvent = Ical.Net.CalendarComponents.CalendarEvent;
using ShirmailAttendee = Shirmail.Domain.Calendar.Attendee;
using EventStatus = Shirmail.Domain.Calendar.EventStatus;
using ShirmailEvent = Shirmail.Domain.Calendar.CalendarEvent;

namespace Shirmail.Infrastructure.Calendar;

/// <summary>iCalendar by Ical.Net: invitations sent and received, files, and later the calendar servers.</summary>
public sealed class IcalCalendarCodec : ICalendarCodec
{
    /// <summary>Biggest iCalendar text read (a calendar part of a message, a server object).</summary>
    public const int MaxLength = 1024 * 1024;

    private const int MaxEvents = 500;

    /// <summary>Biggest .ics file read.</summary>
    public const int MaxFileLength = 32 * 1024 * 1024;

    /// <summary>Most events read from one .ics file.</summary>
    public const int MaxFileEvents = 50_000;

    public string Write(ItipMethod method, IReadOnlyList<ShirmailEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var calendar = new Ical.Net.Calendar { ProductId = "-//Shirmail//Shirmail//EN" };
        if (method != ItipMethod.Store)
        {
            calendar.Method = method.ToString().ToUpperInvariant();
        }

        foreach (var zone in events.Where(e => !e.IsAllDay).Select(e => IcalTime.Zone(e.TimeZone)).Where(z => z != "UTC").Distinct(StringComparer.Ordinal))
        {
            calendar.AddTimeZone(zone);
        }

        foreach (var item in events)
        {
            calendar.Events.Add(ToIcal(item, method));
        }

        return new CalendarSerializer().SerializeToString(calendar) ?? string.Empty;
    }

    public ItipMessage? Read(string text, CalendarId calendar) => Read(text, calendar, MaxLength, MaxEvents);

    public ItipMessage? ReadFile(string text, CalendarId calendar) => Read(text, calendar, MaxFileLength, MaxFileEvents);

    private static ItipMessage? Read(string text, CalendarId calendar, int maxLength, int maxEvents)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > maxLength || !text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        Ical.Net.Calendar? parsed;
        try
        {
            parsed = Ical.Net.Calendar.Load(text);
        }
#pragma warning disable CA1031 // Untrusted input from a message: any parsing failure means "not a calendar".
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }

        if (parsed is null || parsed.Events.Count == 0)
        {
            return null;
        }

        var method = (parsed.Method ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "REQUEST" => ItipMethod.Request,
            "REPLY" => ItipMethod.Reply,
            "CANCEL" => ItipMethod.Cancel,
            "COUNTER" => ItipMethod.Counter,
            _ => ItipMethod.Publish,
        };
        var events = new List<ShirmailEvent>();
        foreach (var item in parsed.Events.Take(maxEvents))
        {
            if (FromIcal(item, calendar) is { } converted)
            {
                events.Add(converted);
            }
        }

        return events.Count == 0 ? null : new ItipMessage(method, [.. events.OrderBy(e => e.RecurrenceId is not null).ThenBy(e => e.RecurrenceId)]);
    }

    private static IcalEvent ToIcal(ShirmailEvent item, ItipMethod method)
    {
        var zone = IcalTime.Zone(item.TimeZone);
        var ical = new IcalEvent
        {
            Uid = item.Uid,
            Summary = item.Title,
            Location = string.IsNullOrEmpty(item.Location) ? null : item.Location,
            Description = string.IsNullOrEmpty(item.Description) ? null : item.Description,
            DtStart = IcalTime.At(item.Start, item.IsAllDay, zone),
            DtEnd = IcalTime.At(item.End, item.IsAllDay, zone),
            Sequence = item.Sequence,
            DtStamp = new CalDateTime(DateTime.UtcNow, "UTC", true),
            LastModified = new CalDateTime(item.UpdatedAt.UtcDateTime, "UTC", true),
            Status = method == ItipMethod.Cancel ? "CANCELLED" : item.Status switch
            {
                EventStatus.Tentative => "TENTATIVE",
                EventStatus.Cancelled => "CANCELLED",
                _ => "CONFIRMED",
            },
        };
        if (item.RecurrenceRule is { } rule)
        {
            ical.RecurrenceRule = new RecurrenceRule(rule);
            foreach (var removed in item.ExceptionDates)
            {
                ical.ExceptionDates.Add(IcalTime.At(removed, item.IsAllDay, zone));
            }
        }

        if (item.RecurrenceId is { } recurrence)
        {
#pragma warning disable CS0618 // RECURRENCE-ID without RANGE: the only form Shirmail writes.
            ical.RecurrenceId = IcalTime.At(recurrence, item.IsAllDay, zone);
#pragma warning restore CS0618
        }

        if (item.Organizer is { } organizer)
        {
            ical.Organizer = new Organizer($"mailto:{organizer.Email}") { CommonName = Name(organizer) };
        }

        if (method == ItipMethod.Store)
        {
            foreach (var reminder in item.Reminders)
            {
                ical.Alarms.Add(new Ical.Net.CalendarComponents.Alarm
                {
                    Action = "DISPLAY",
                    Description = string.IsNullOrEmpty(item.Title) ? "Reminder" : item.Title,
                    Trigger = new Trigger(Duration.FromTimeSpanExact(-reminder)),
                });
            }
        }

        foreach (var attendee in item.Attendees)
        {
            var added = new IcalAttendee($"mailto:{attendee.Email}")
            {
                CommonName = Name(attendee),
                ParticipationStatus = attendee.Status switch
                {
                    ParticipationStatus.Accepted => "ACCEPTED",
                    ParticipationStatus.Tentative => "TENTATIVE",
                    ParticipationStatus.Declined => "DECLINED",
                    ParticipationStatus.Delegated => "DELEGATED",
                    _ => "NEEDS-ACTION",
                },
                Role = attendee.Role switch
                {
                    AttendeeRole.Optional => "OPT-PARTICIPANT",
                    AttendeeRole.Chair => "CHAIR",
                    AttendeeRole.NonParticipant => "NON-PARTICIPANT",
                    _ => "REQ-PARTICIPANT",
                },
                Rsvp = (method == ItipMethod.Request || method == ItipMethod.Store) && attendee.ResponseRequested,
            };
            if (method == ItipMethod.Store)
            {
                // Shirmail writes to the participants itself (iMIP), the same way for every provider.
                added.Parameters.Set("SCHEDULE-AGENT", "CLIENT");
            }

            ical.Attendees.Add(added);
        }

        return ical;
    }

    private static ShirmailEvent? FromIcal(IcalEvent item, CalendarId calendar)
    {
        if (string.IsNullOrWhiteSpace(item.Uid) || item.DtStart is null)
        {
            return null;
        }

        var allDay = !item.DtStart.HasTime;
        var start = IcalTime.Instant(item.DtStart, allDay);
        var end = item.DtEnd is { } dtEnd ? IcalTime.Instant(dtEnd, allDay)
            : item.Duration is { } duration ? IcalTime.Instant(item.DtStart.Add(duration), allDay)
            : allDay ? start.AddDays(1) : start;
        if (end <= start)
        {
            end = allDay ? start.AddDays(1) : start.AddMinutes(30);
        }

        var zone = item.DtStart.TzId is { Length: > 0 } tz && TimeZoneInfo.TryFindSystemTimeZoneById(tz, out _) ? tz : "UTC";
        return new ShirmailEvent
        {
            CalendarId = calendar,
            Uid = item.Uid.Trim(),
            Title = Clip(item.Summary, ShirmailEvent.MaxTitleLength),
            Location = Clip(item.Location, 1000),
            Description = Clip(item.Description, 20_000),
            Start = start,
            End = end,
            IsAllDay = allDay,
            TimeZone = zone,
            RecurrenceRule = item.RecurrenceRule?.ToString() is { Length: > 0 } rule ? rule.Replace("RRULE:", string.Empty, StringComparison.OrdinalIgnoreCase) : null,
            ExceptionDates = item.ExceptionDates is null ? [] : [.. item.ExceptionDates.GetAllDates().Select(d => IcalTime.Instant(d, allDay))],
#pragma warning disable CS0618 // RANGE=THISANDFUTURE is read as this date only.
            RecurrenceId = item.RecurrenceId is { } recurrence ? IcalTime.Instant(recurrence, allDay) : null,
#pragma warning restore CS0618
            Status = (item.Status ?? string.Empty).ToUpperInvariant() switch
            {
                "TENTATIVE" => EventStatus.Tentative,
                "CANCELLED" => EventStatus.Cancelled,
                _ => EventStatus.Confirmed,
            },
            Organizer = item.Organizer?.Value is { } organizer ? new ShirmailAttendee(Address(organizer), item.Organizer.CommonName ?? string.Empty) : null,
            Attendees = [.. item.Attendees.Where(a => a.Value is not null).Take(500).Select(a => new ShirmailAttendee(Address(a.Value!), a.CommonName ?? string.Empty)
            {
                Status = (a.ParticipationStatus ?? string.Empty).ToUpperInvariant() switch
                {
                    "ACCEPTED" => ParticipationStatus.Accepted,
                    "TENTATIVE" => ParticipationStatus.Tentative,
                    "DECLINED" => ParticipationStatus.Declined,
                    "DELEGATED" => ParticipationStatus.Delegated,
                    _ => ParticipationStatus.NeedsAction,
                },
                Role = (a.Role ?? string.Empty).ToUpperInvariant() switch
                {
                    "OPT-PARTICIPANT" => AttendeeRole.Optional,
                    "CHAIR" => AttendeeRole.Chair,
                    "NON-PARTICIPANT" => AttendeeRole.NonParticipant,
                    _ => AttendeeRole.Required,
                },
                ResponseRequested = a.Rsvp,
            })],
            Sequence = Math.Max(0, item.Sequence),
            Reminders = [.. item.Alarms
                .Where(a => a.Trigger is { IsRelative: true, Duration: { } d } && d.Sign <= 0 && !string.Equals(a.Trigger.Related, "END", StringComparison.OrdinalIgnoreCase))
                .Select(a => -a.Trigger!.Duration!.Value.ToTimeSpanUnspecified())
                .Where(r => r >= TimeSpan.Zero && r <= TimeSpan.FromDays(28))
                .Distinct()
                .Take(5)],
            UpdatedAt = item.LastModified is { } modified ? new DateTimeOffset(DateTime.SpecifyKind(modified.AsUtc, DateTimeKind.Utc)) : DateTimeOffset.UtcNow,
        };
    }

    private static string Address(Uri uri) => (uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase) ? uri.OriginalString[7..] : uri.OriginalString).Trim();

    private static string? Name(ShirmailAttendee attendee) => string.IsNullOrWhiteSpace(attendee.Name) ? null : attendee.Name;

    private static string Clip(string? text, int max) => text is null ? string.Empty : text.Length > max ? text[..max] : text;
}

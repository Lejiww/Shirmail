// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Calendar;
using Shirmail.Domain.Calendar;
using Shirmail.Infrastructure.Calendar;

namespace Shirmail.Infrastructure.Tests.Calendar;

/// <summary>iCalendar written for invitations and read from messages (RFC 5545, iTIP RFC 5546).</summary>
public sealed class CalendarCodecTests
{
    private static readonly CalendarId Calendar = new(7);
    private readonly IcalCalendarCodec _codec = new();

    private static DateTimeOffset Paris(int month, int day, int hour) =>
        new(new DateTime(2026, month, day, hour, 0, 0), TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris").GetUtcOffset(new DateTime(2026, month, day, hour, 0, 0)));

    [Fact]
    public void A_meeting_series_survives_a_round_trip()
    {
        var series = new CalendarEvent
        {
            CalendarId = new CalendarId(1),
            Uid = "weekly-123@shirmail",
            Title = "Weekly review",
            Location = "Room 2",
            Description = "Agenda:\nfigures",
            Start = Paris(10, 19, 9),
            End = Paris(10, 19, 10),
            TimeZone = "Europe/Paris",
            RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO;COUNT=10",
            ExceptionDates = [Paris(11, 2, 9)],
            Sequence = 3,
            Reminders = [TimeSpan.FromMinutes(15)],
            Organizer = new Attendee("ada@example.org", "Ada Lovelace"),
            Attendees = [new Attendee("sam@example.org", "Sam") { Status = ParticipationStatus.Accepted }, new Attendee("bob@example.org", string.Empty) { Role = AttendeeRole.Optional }],
        };
        var moved = series with { RecurrenceRule = null, ExceptionDates = [], RecurrenceId = Paris(11, 9, 9), Start = Paris(11, 9, 14), End = Paris(11, 9, 15) };

        var text = _codec.Write(ItipMethod.Request, [series, moved]);

        Assert.Contains("METHOD:REQUEST", text, StringComparison.Ordinal);
        Assert.Contains("BEGIN:VTIMEZONE", text, StringComparison.Ordinal);
        Assert.Contains("TZID:Europe/Paris", text, StringComparison.Ordinal);
        Assert.DoesNotContain("VALARM", text, StringComparison.Ordinal); // reminders are the user's own

        var read = _codec.Read(text, Calendar)!;
        Assert.Equal(ItipMethod.Request, read.Method);
        Assert.Equal(2, read.Events.Count);
        var main = read.Main!;
        Assert.Equal(Calendar, main.CalendarId);
        Assert.True(main.Id.IsNew);
        Assert.Equal(("weekly-123@shirmail", "Weekly review", "Room 2", "Agenda:\nfigures"), (main.Uid, main.Title, main.Location, main.Description));
        Assert.Equal((Paris(10, 19, 9), Paris(10, 19, 10)), (main.Start, main.End));
        Assert.Equal("Europe/Paris", main.TimeZone);
        Assert.Contains("FREQ=WEEKLY", main.RecurrenceRule, StringComparison.Ordinal);
        Assert.Contains("COUNT=10", main.RecurrenceRule, StringComparison.Ordinal);
        Assert.Equal([Paris(11, 2, 9)], main.ExceptionDates);
        Assert.Equal(3, main.Sequence);
        Assert.Equal(("ada@example.org", "Ada Lovelace"), (main.Organizer!.Email, main.Organizer.Name));
        Assert.Equal(2, main.Attendees.Count);
        Assert.Equal(ParticipationStatus.Accepted, main.Attendees.Single(a => a.Is("sam@example.org")).Status);
        Assert.Equal(AttendeeRole.Optional, main.Attendees.Single(a => a.Is("bob@example.org")).Role);
        Assert.True(main.Attendees.Single(a => a.Is("bob@example.org")).ResponseRequested);
        var copy = read.Events[1];
        Assert.Equal(Paris(11, 9, 9), copy.RecurrenceId);
        Assert.Equal(Paris(11, 9, 14), copy.Start);
    }

    [Fact]
    public void A_whole_day_event_keeps_its_dates()
    {
        var day = new CalendarEvent
        {
            CalendarId = new CalendarId(1),
            Uid = "holiday@shirmail",
            Title = "Holiday",
            Start = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero),
            IsAllDay = true,
        };

        var text = _codec.Write(ItipMethod.Publish, [day]);
        Assert.Contains("DTSTART;VALUE=DATE:20261224", text, StringComparison.Ordinal);

        var read = _codec.Read(text, Calendar)!.Main!;
        Assert.True(read.IsAllDay);
        Assert.Equal((day.Start, day.End), (read.Start, read.End));
    }

    [Fact]
    public void An_invitation_from_another_client_is_read()
    {
        const string invitation = """
            BEGIN:VCALENDAR
            PRODID:-//Google Inc//Google Calendar 70.9054//EN
            VERSION:2.0
            CALSCALE:GREGORIAN
            METHOD:REQUEST
            BEGIN:VEVENT
            DTSTART:20261105T130000Z
            DTEND:20261105T140000Z
            DTSTAMP:20261103T090000Z
            ORGANIZER;CN=Sam Martin:mailto:sam@example.org
            UID:abc123@google.com
            ATTENDEE;CUTYPE=INDIVIDUAL;ROLE=REQ-PARTICIPANT;PARTSTAT=ACCEPTED;CN=Sam Martin;X-NUM-GUESTS=0:mailto:sam@example.org
            ATTENDEE;CUTYPE=INDIVIDUAL;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE;CN=helene@example.org;X-NUM-GUESTS=0:mailto:helene@example.org
            CREATED:20261103T085900Z
            DESCRIPTION:Let us talk about the quote.
            LAST-MODIFIED:20261103T090000Z
            LOCATION:https://meet.example.org/abc
            SEQUENCE:0
            STATUS:CONFIRMED
            SUMMARY:Quote review
            TRANSP:OPAQUE
            END:VEVENT
            END:VCALENDAR
            """;

        var read = _codec.Read(invitation, Calendar)!;

        Assert.Equal(ItipMethod.Request, read.Method);
        var item = read.Main!;
        Assert.Equal("Quote review", item.Title);
        Assert.Equal(new DateTimeOffset(2026, 11, 5, 13, 0, 0, TimeSpan.Zero), item.Start);
        Assert.Equal("sam@example.org", item.Organizer!.Email);
        var me = item.Attendees.Single(a => a.Is("helene@example.org"));
        Assert.Equal(ParticipationStatus.NeedsAction, me.Status);
        Assert.True(me.ResponseRequested);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("BEGIN:VCALENDAR\nVERSION:2.0\nEND:VCALENDAR")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VEVENT\nSUMMARY:No uid nor start\nEND:VEVENT\nEND:VCALENDAR")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VEVENT\nDTSTART:garbage\nUID:x\nEND:VEVENT")]
    public void Bad_input_is_not_a_calendar(string text) => Assert.Null(_codec.Read(text, Calendar));
}

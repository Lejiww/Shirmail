// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Calendar;
using Shirmail.Domain.Calendar;
using Shirmail.Infrastructure.Calendar;
using Shirmail.Infrastructure.Storage;
using Shirmail.Infrastructure.Tests.Storage;

namespace Shirmail.Infrastructure.Tests.Calendar;

/// <summary>Calendars and events in SQLite, series computed by Ical.Net, changes and their undo.</summary>
public sealed class CalendarTests : IAsyncDisposable
{
    private const string Paris = "Europe/Paris";

    private readonly TempDatabase _db = new();
    private readonly IcalRecurrenceExpander _recurrence = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private SqliteCalendarStore Store() => new(_db.Database);

    private ManageEvents Manage() => new(Store(), _recurrence, TimeProvider.System, NullLogger<ManageEvents>.Instance);

    private CalendarQueries Queries() => new(Store(), _recurrence);

    private static DateTimeOffset ParisTime(int year, int month, int day, int hour, int minute = 0)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(Paris);
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private async Task<CalendarInfo> CalendarAsync(bool readOnly = false) =>
        await Store().SaveCalendarAsync(new CalendarInfo(default, null, "Personal", CalendarSource.Local) { IsReadOnly = readOnly }, Ct);

    private static CalendarEvent Event(CalendarId calendar, DateTimeOffset start, TimeSpan duration, string title = "Meeting") => new()
    {
        CalendarId = calendar,
        Uid = CalendarEvent.NewUid(),
        Title = title,
        Start = start,
        End = start + duration,
        TimeZone = Paris,
    };

    [Fact]
    public void A_weekly_series_keeps_its_local_time_across_daylight_saving_changes()
    {
        var series = Event(new CalendarId(1), ParisTime(2026, 10, 19, 9), TimeSpan.FromHours(1)) with { RecurrenceRule = "FREQ=WEEKLY;COUNT=4" };

        var dates = _recurrence.Occurrences(series, ParisTime(2026, 10, 1, 0), ParisTime(2026, 12, 1, 0));

        // 25 October 2026: Paris goes from UTC+2 to UTC+1; the meeting stays at 9:00 local time.
        Assert.Equal([ParisTime(2026, 10, 19, 9), ParisTime(2026, 10, 26, 9), ParisTime(2026, 11, 2, 9), ParisTime(2026, 11, 9, 9)], dates);
        Assert.Equal(TimeSpan.FromHours(7), dates[0].UtcDateTime.TimeOfDay);
        Assert.Equal(TimeSpan.FromHours(8), dates[1].UtcDateTime.TimeOfDay);
    }

    [Fact]
    public void Removed_dates_and_the_period_limit_the_occurrences()
    {
        var series = Event(new CalendarId(1), ParisTime(2026, 11, 2, 14), TimeSpan.FromMinutes(30)) with
        {
            RecurrenceRule = "FREQ=DAILY",
            ExceptionDates = [ParisTime(2026, 11, 4, 14)],
        };

        var dates = _recurrence.Occurrences(series, ParisTime(2026, 11, 3, 0), ParisTime(2026, 11, 6, 0));

        Assert.Equal([ParisTime(2026, 11, 3, 14), ParisTime(2026, 11, 5, 14)], dates);
    }

    [Fact]
    public void An_occurrence_that_started_before_the_period_still_overlaps_it()
    {
        var series = Event(new CalendarId(1), ParisTime(2026, 11, 2, 23), TimeSpan.FromHours(3)) with { RecurrenceRule = "FREQ=DAILY;COUNT=3" };

        var dates = _recurrence.Occurrences(series, ParisTime(2026, 11, 3, 0), ParisTime(2026, 11, 3, 12));

        Assert.Equal([ParisTime(2026, 11, 2, 23)], dates);
    }

    [Fact]
    public void Whole_day_series_stay_on_their_dates()
    {
        var day = new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);
        var series = Event(new CalendarId(1), day, TimeSpan.FromDays(1)) with { IsAllDay = true, RecurrenceRule = "FREQ=YEARLY" };

        var dates = _recurrence.Occurrences(series, new DateTimeOffset(2027, 12, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal([new DateTimeOffset(2027, 12, 25, 0, 0, 0, TimeSpan.Zero)], dates);
        Assert.Equal(EventProblem.None, series.Validate());
    }

    [Theory]
    [InlineData("FREQ=WEEKLY;BYDAY=MO,WE,FR", true)]
    [InlineData("FREQ=MONTHLY;BYDAY=-1FR;UNTIL=20271231T000000Z", true)]
    [InlineData("FREQ=SOMETIMES", false)]
    [InlineData("hello", false)]
    [InlineData("", false)]
    public void Rules_are_checked(string rule, bool valid) => Assert.Equal(valid, _recurrence.IsValid(rule));

    [Fact]
    public async Task Events_are_checked_saved_listed_and_deleted()
    {
        var calendar = await CalendarAsync();
        var manage = Manage();
        var start = ParisTime(2026, 11, 3, 10);

        Assert.Equal(EventProblem.EndBeforeStart, (await manage.SaveAsync(Event(calendar.Id, start, TimeSpan.Zero), Ct)).Result.Problem);
        Assert.Equal(EventProblem.CalendarMissing, (await manage.SaveAsync(Event(new CalendarId(999), start, TimeSpan.FromHours(1)), Ct)).Result.Problem);
        Assert.Equal(EventProblem.RecurrenceInvalid, (await manage.SaveAsync(Event(calendar.Id, start, TimeSpan.FromHours(1)) with { RecurrenceRule = "nope" }, Ct)).Result.Problem);

        var meeting = Event(calendar.Id, start, TimeSpan.FromHours(1), "  Weekly review ") with
        {
            Location = "Room 2",
            Reminders = [TimeSpan.FromMinutes(15)],
            Attendees = [new Attendee("sam@example.org", "Sam") { Status = ParticipationStatus.Accepted }],
            Organizer = new Attendee("ada@example.org", "Ada"),
        };
        var (result, _) = await manage.SaveAsync(meeting, Ct);
        Assert.True(result.Saved);

        var shown = await Queries().OccurrencesAsync(ParisTime(2026, 11, 3, 0), ParisTime(2026, 11, 4, 0), Ct);
        var only = Assert.Single(shown);
        Assert.Equal("Weekly review", only.Event.Title);
        Assert.Equal(start, only.Start);
        Assert.Equal([TimeSpan.FromMinutes(15)], only.Event.Reminders);
        Assert.Equal(ParticipationStatus.Accepted, Assert.Single(only.Event.Attendees).Status);
        Assert.Equal("Ada", only.Event.Organizer!.Name);
        Assert.Empty(await Queries().OccurrencesAsync(ParisTime(2026, 11, 4, 0), ParisTime(2026, 11, 5, 0), Ct));

        // Moving a meeting raises its sequence (participants will get the update).
        var (moved, _) = await manage.MoveAsync(only, start.AddHours(2), start.AddHours(3), EditScope.WholeSeries, Ct);
        Assert.Equal(1, moved.Event!.Sequence);

        var change = await manage.DeleteAsync(new EventOccurrence(moved.Event, moved.Event.Start, moved.Event.End), EditScope.WholeSeries, Ct);
        Assert.Empty(await Queries().OccurrencesAsync(ParisTime(2026, 11, 3, 0), ParisTime(2026, 11, 4, 0), Ct));

        await manage.UndoAsync(change!, Ct);
        var back = Assert.Single(await Queries().OccurrencesAsync(ParisTime(2026, 11, 3, 0), ParisTime(2026, 11, 4, 0), Ct));
        Assert.Equal(meeting.Uid, back.Event.Uid);
        Assert.Equal(start.AddHours(2), back.Start);
    }

    [Fact]
    public async Task One_date_of_a_series_can_be_moved_deleted_and_put_back()
    {
        var calendar = await CalendarAsync();
        var manage = Manage();
        var (saved, _) = await manage.SaveAsync(Event(calendar.Id, ParisTime(2026, 11, 2, 9), TimeSpan.FromHours(1), "Stand-up") with { RecurrenceRule = "FREQ=DAILY;COUNT=5" }, Ct);
        Assert.True(saved.Saved);
        var week = (ParisTime(2026, 11, 2, 0), ParisTime(2026, 11, 9, 0));

        var occurrences = await Queries().OccurrencesAsync(week.Item1, week.Item2, Ct);
        Assert.Equal(5, occurrences.Count);

        // Wednesday only, one hour later.
        var wednesday = occurrences[2];
        var (moved, moveChange) = await manage.MoveAsync(wednesday, wednesday.Start.AddHours(1), wednesday.End.AddHours(1), EditScope.ThisOccurrence, Ct);
        Assert.True(moved.Saved);
        occurrences = await Queries().OccurrencesAsync(week.Item1, week.Item2, Ct);
        Assert.Equal(5, occurrences.Count);
        Assert.Equal(ParisTime(2026, 11, 4, 10), occurrences[2].Start);
        Assert.Equal(ParisTime(2026, 11, 4, 9), occurrences[2].RecurrenceId);
        Assert.Equal(ParisTime(2026, 11, 3, 9), occurrences[1].Start);

        // Moving it again changes the same copy, not a new one.
        var (again, _) = await manage.MoveAsync(occurrences[2], ParisTime(2026, 11, 4, 16), ParisTime(2026, 11, 4, 17), EditScope.ThisOccurrence, Ct);
        Assert.Equal(moved.Event!.Id, again.Event!.Id);

        // Friday deleted, then put back.
        var friday = (await Queries().OccurrencesAsync(week.Item1, week.Item2, Ct))[4];
        var deleted = await manage.DeleteAsync(friday, EditScope.ThisOccurrence, Ct);
        Assert.Equal(4, (await Queries().OccurrencesAsync(week.Item1, week.Item2, Ct)).Count);
        await manage.UndoAsync(deleted!, Ct);
        Assert.Equal(5, (await Queries().OccurrencesAsync(week.Item1, week.Item2, Ct)).Count);

        // The changed Wednesday goes back into the series when its first move is undone.
        await manage.UndoAsync(moveChange!, Ct);
        occurrences = await Queries().OccurrencesAsync(week.Item1, week.Item2, Ct);
        Assert.Equal(ParisTime(2026, 11, 4, 9), occurrences[2].Start);
    }

    [Fact]
    public async Task Moving_the_whole_series_moves_every_date_by_the_same_amount()
    {
        var calendar = await CalendarAsync();
        var manage = Manage();
        await manage.SaveAsync(Event(calendar.Id, ParisTime(2026, 11, 2, 9), TimeSpan.FromHours(1)) with { RecurrenceRule = "FREQ=DAILY;COUNT=3" }, Ct);
        var week = (ParisTime(2026, 11, 2, 0), ParisTime(2026, 11, 9, 0));
        var tuesday = (await Queries().OccurrencesAsync(week.Item1, week.Item2, Ct))[1];

        await manage.MoveAsync(tuesday, tuesday.Start.AddMinutes(30), tuesday.End.AddMinutes(60), EditScope.WholeSeries, Ct);

        var occurrences = await Queries().OccurrencesAsync(week.Item1, week.Item2, Ct);
        Assert.Equal([ParisTime(2026, 11, 2, 9, 30), ParisTime(2026, 11, 3, 9, 30), ParisTime(2026, 11, 4, 9, 30)], occurrences.Select(o => o.Start));
        Assert.All(occurrences, o => Assert.Equal(TimeSpan.FromMinutes(90), o.End - o.Start));
    }

    [Fact]
    public async Task Hidden_and_read_only_calendars_are_respected()
    {
        var readOnly = await CalendarAsync(readOnly: true);
        var manage = Manage();
        Assert.Equal(EventProblem.CalendarReadOnly, (await manage.SaveAsync(Event(readOnly.Id, ParisTime(2026, 11, 3, 9), TimeSpan.FromHours(1)), Ct)).Result.Problem);

        var calendar = await CalendarAsync();
        await manage.SaveAsync(Event(calendar.Id, ParisTime(2026, 11, 3, 9), TimeSpan.FromHours(1)), Ct);
        await Store().SaveCalendarAsync(calendar with { IsVisible = false }, Ct);

        Assert.Empty(await Queries().OccurrencesAsync(ParisTime(2026, 11, 3, 0), ParisTime(2026, 11, 4, 0), Ct));
    }

    [Fact]
    public async Task The_calendar_of_a_removed_account_keeps_its_events()
    {
        var account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(account, Ct);
        var calendar = await Store().SaveCalendarAsync(new CalendarInfo(default, account.Id, "ada@example.org", CalendarSource.Local), Ct);
        await Manage().SaveAsync(Event(calendar.Id, ParisTime(2026, 11, 3, 9), TimeSpan.FromHours(1)), Ct);

        await _db.Accounts.DeleteAsync(account.Id, Ct);

        var kept = Assert.Single(await Store().ListCalendarsAsync(Ct));
        Assert.Null(kept.AccountId);
        Assert.Single(await Queries().OccurrencesAsync(ParisTime(2026, 11, 3, 0), ParisTime(2026, 11, 4, 0), Ct));
    }
}

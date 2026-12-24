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

/// <summary>Reminders: due once, kept across restarts, for every date of a series.</summary>
public sealed class ReminderTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 3, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDatabase _db = new();
    private readonly IcalRecurrenceExpander _recurrence = new();
    private readonly ManualTime _time = new(Start);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private EventReminders Reminders() => new(new CalendarQueries(new SqliteCalendarStore(_db.Database), _recurrence), new SqliteCalendarStore(_db.Database), _time);

    private async Task<CalendarId> CalendarAsync() =>
        (await new SqliteCalendarStore(_db.Database).SaveCalendarAsync(new CalendarInfo(default, null, string.Empty, CalendarSource.Local), Ct)).Id;

    private async Task SaveAsync(CalendarEvent item)
    {
        var manage = new ManageEvents(new SqliteCalendarStore(_db.Database), _recurrence, _time, NullLogger<ManageEvents>.Instance);
        Assert.True((await manage.SaveAsync(item, Ct)).Result.Saved);
    }

    private static CalendarEvent Event(CalendarId calendar, DateTimeOffset start, params int[] minutesBefore) => new()
    {
        CalendarId = calendar,
        Uid = CalendarEvent.NewUid(),
        Title = "Dentist",
        Start = start,
        End = start.AddHours(1),
        TimeZone = "UTC",
        Reminders = [.. minutesBefore.Select(m => TimeSpan.FromMinutes(m))],
    };

    [Fact]
    public async Task Occurrences_are_kept_between_checks_until_an_event_changes()
    {
        var calendar = await CalendarAsync();
        var store = new SqliteCalendarStore(_db.Database);
        var manage = new ManageEvents(store, _recurrence, _time, NullLogger<ManageEvents>.Instance);
        using var reminders = new EventReminders(new CalendarQueries(store, _recurrence), store, _time, manage);
        Assert.Empty(await reminders.CheckAsync(Ct));
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(await reminders.CheckAsync(Ct));

        // Written behind its back: the kept occurrences do not have it yet.
        await store.SaveEventAsync(Event(calendar, Start.AddMinutes(10), 5), Ct);
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty(await reminders.CheckAsync(Ct));

        // A change through the calendar is seen at the next check.
        Assert.True((await manage.SaveAsync(Event(calendar, Start.AddMinutes(20), 10), Ct)).Result.Saved);
        _time.Advance(TimeSpan.FromMinutes(5));
        var due = Assert.Single(await reminders.CheckAsync(Ct));
        Assert.Equal(Start.AddMinutes(10), due.At);
    }

    [Fact]
    public async Task A_reminder_is_due_once_at_its_time()
    {
        var calendar = await CalendarAsync();
        await SaveAsync(Event(calendar, Start.AddMinutes(30), 15));
        using var reminders = Reminders();

        Assert.Empty(await reminders.CheckAsync(Ct)); // first check: nothing from the past
        _time.Advance(TimeSpan.FromMinutes(14));
        Assert.Empty(await reminders.CheckAsync(Ct));
        _time.Advance(TimeSpan.FromMinutes(1));
        var due = Assert.Single(await reminders.CheckAsync(Ct));
        Assert.Equal(Start.AddMinutes(15), due.At);
        Assert.Equal("Dentist", due.Occurrence.Event.Title);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(await reminders.CheckAsync(Ct)); // never twice
    }

    [Fact]
    public async Task The_next_reminder_is_known_in_advance()
    {
        var calendar = await CalendarAsync();
        await SaveAsync(Event(calendar, Start.AddMinutes(30), 15, 5));
        await SaveAsync(Event(calendar, Start.AddMinutes(20), 10) with { Status = EventStatus.Cancelled });
        using var reminders = Reminders();

        Assert.Null(await reminders.NextAsync(Start.AddMinutes(14), Ct));
        Assert.Equal(Start.AddMinutes(15), await reminders.NextAsync(Start.AddHours(1), Ct));
        _time.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(Start.AddMinutes(25), await reminders.NextAsync(Start.AddHours(1), Ct));
        _time.Advance(TimeSpan.FromMinutes(15));
        Assert.Null(await reminders.NextAsync(Start.AddHours(1), Ct));
    }

    [Fact]
    public async Task A_reminder_missed_while_closed_is_shown_at_start_up_unless_the_event_is_over()
    {
        var calendar = await CalendarAsync();
        await SaveAsync(Event(calendar, Start.AddHours(2), 60));
        await SaveAsync(Event(calendar, Start.AddMinutes(20), 10) with { Title = "Over" });
        using (var first = Reminders())
        {
            Assert.Empty(await first.CheckAsync(Ct));
        }

        // Shirmail closed for 1 h 30: the first reminder (due at 9:00) is shown when it opens again;
        // the second event is over, its reminder is not shown.
        _time.Advance(TimeSpan.FromMinutes(90));
        using var restarted = Reminders();
        var due = Assert.Single(await restarted.CheckAsync(Ct));
        Assert.Equal("Dentist", due.Occurrence.Event.Title);
        Assert.Empty(await restarted.CheckAsync(Ct));
    }

    [Fact]
    public async Task Every_date_of_a_series_has_its_reminder_and_several_due_at_once_show_one()
    {
        var calendar = await CalendarAsync();
        await SaveAsync(Event(calendar, Start.AddMinutes(30), 5, 15) with { RecurrenceRule = "FREQ=DAILY;COUNT=3" });
        using var reminders = Reminders();
        Assert.Empty(await reminders.CheckAsync(Ct));

        _time.Advance(TimeSpan.FromMinutes(26)); // both reminders of today are past: one is shown
        var today = Assert.Single(await reminders.CheckAsync(Ct));
        Assert.Equal(Start.AddMinutes(25), today.At);

        _time.Advance(TimeSpan.FromDays(1) - TimeSpan.FromMinutes(11)); // tomorrow 8:15, the 15-minute reminder
        var tomorrow = Assert.Single(await reminders.CheckAsync(Ct));
        Assert.Equal(Start.AddDays(1).AddMinutes(30), tomorrow.Occurrence.Start);
    }

    [Fact]
    public async Task Events_without_reminder_or_in_hidden_calendars_are_quiet()
    {
        var store = new SqliteCalendarStore(_db.Database);
        var calendar = await CalendarAsync();
        await SaveAsync(Event(calendar, Start.AddMinutes(30)));
        var hidden = await store.SaveCalendarAsync(new CalendarInfo(default, null, "Hidden", CalendarSource.Local) { IsVisible = false }, Ct);
        await SaveAsync(Event(hidden.Id, Start.AddMinutes(30), 15));
        using var reminders = Reminders();

        Assert.Empty(await reminders.CheckAsync(Ct));
        _time.Advance(TimeSpan.FromMinutes(20));
        Assert.Empty(await reminders.CheckAsync(Ct));
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}

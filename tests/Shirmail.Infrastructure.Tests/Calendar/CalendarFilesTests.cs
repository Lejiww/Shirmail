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

/// <summary>.ics files in and out, and the search of the calendars, with the real codec and database.</summary>
public sealed class CalendarFilesTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDatabase _db = new();
    private readonly IcalCalendarCodec _codec = new();
    private readonly IcalRecurrenceExpander _recurrence = new();
    private SqliteCalendarStore _store = null!;
    private ManageEvents _events = null!;
    private CalendarFiles _files = null!;
    private CalendarId _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(account, Ct);
        _store = new SqliteCalendarStore(_db.Database);
        _events = new ManageEvents(_store, _recurrence, TimeProvider.System, NullLogger<ManageEvents>.Instance);
        _files = new CalendarFiles(_store, _codec, _events, TimeProvider.System, NullLogger<CalendarFiles>.Instance);
        _calendar = (await new CalendarSetup(_store, NullLogger<CalendarSetup>.Instance).EnsureAsync([account], Ct)).Single().Id;
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private CalendarEvent Event(string title, DateTimeOffset start, string? rule = null) => new()
    {
        CalendarId = _calendar,
        Uid = CalendarEvent.NewUid(),
        Title = title,
        Start = start,
        End = start.AddHours(1),
        TimeZone = "Europe/Paris",
        RecurrenceRule = rule,
        Reminders = [TimeSpan.FromMinutes(10)],
    };

    [Fact]
    public async Task A_calendar_written_to_a_file_comes_back_whole_into_another_and_again_changes_nothing()
    {
        var series = (await _events.SaveAsync(Event("Stand-up", Now.AddDays(1), "FREQ=DAILY;COUNT=5"), Ct)).Result.Event!;
        await _store.SaveEventAsync(series with { Id = default, RecurrenceId = series.Start.AddDays(2), RecurrenceRule = null, Start = series.Start.AddDays(2).AddHours(3), End = series.Start.AddDays(2).AddHours(4), Title = "Stand-up (late)" }, Ct);
        await _events.SaveAsync(Event("Dentist", Now.AddDays(3)) with { Location = "12 rue Haute", Description = "Bring the card" }, Ct);

        var text = await _files.ExportAsync(_calendar, Ct);
        Assert.NotNull(text);
        Assert.Contains("BEGIN:VCALENDAR", text, StringComparison.Ordinal);
        Assert.Contains("RECURRENCE-ID", text, StringComparison.Ordinal);
        Assert.Contains("BEGIN:VALARM", text, StringComparison.Ordinal); // reminders kept

        var other = (await _store.SaveCalendarAsync(new CalendarInfo(default, null, "Imported", CalendarSource.Local), Ct)).Id;
        var result = await _files.ImportAsync(other, text, Ct);

        Assert.Equal((CalendarImportProblem.None, 2, 0, 0), (result.Problem, result.Added, result.Updated, result.Older));
        var shown = await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Now, Now.AddDays(10), Ct);
        var imported = shown.Where(o => o.Event.CalendarId == other).Select(o => (o.Start, o.Event.Title)).ToList();
        var original = shown.Where(o => o.Event.CalendarId == _calendar).Select(o => (o.Start, o.Event.Title)).ToList();
        Assert.Equal(original, imported);
        Assert.Equal(6, imported.Count);
        var dentist = shown.Single(o => o.Event.CalendarId == other && o.Event.Title == "Dentist").Event;
        Assert.Equal(("12 rue Haute", "Bring the card"), (dentist.Location, dentist.Description));
        Assert.Equal([TimeSpan.FromMinutes(10)], dentist.Reminders);

        // The same file again: the events are recognised by their UID, nothing is doubled.
        var again = await _files.ImportAsync(other, text, Ct);
        Assert.Equal((0, 2), (again.Added, again.Updated));
        Assert.Equal(6, (await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Now, Now.AddDays(10), Ct)).Count(o => o.Event.CalendarId == other));

        // Undone: the calendar is as before the first import.
        await _events.UndoAsync(result.Change!, Ct);
        Assert.DoesNotContain(await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Now, Now.AddDays(10), Ct), o => o.Event.CalendarId == other);
    }

    [Fact]
    public async Task An_older_version_is_not_imported_and_bad_files_or_read_only_calendars_are_refused()
    {
        var saved = (await _events.SaveAsync(Event("Review", Now.AddDays(1)) with { Sequence = 3 }, Ct)).Result.Event!;
        var older = _codec.Write(ItipMethod.Publish, [saved with { Sequence = 1, Title = "Old review" }]);

        var result = await _files.ImportAsync(_calendar, older, Ct);
        Assert.Equal((0, 0, 1), (result.Added, result.Updated, result.Older));
        Assert.Equal("Review", (await _store.GetEventAsync(saved.Id, Ct))!.Title);

        Assert.Equal(CalendarImportProblem.NotACalendar, (await _files.ImportAsync(_calendar, "not a calendar", Ct)).Problem);
        Assert.Equal(CalendarImportProblem.NotACalendar, (await _files.ImportAsync(_calendar, "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n", Ct)).Problem);
        var readOnly = (await _store.SaveCalendarAsync(new CalendarInfo(default, null, "Holidays", CalendarSource.Local) { IsReadOnly = true }, Ct)).Id;
        Assert.Equal(CalendarImportProblem.CalendarNotWritable, (await _files.ImportAsync(readOnly, older, Ct)).Problem);
        Assert.Null(await _files.ExportAsync(readOnly, Ct)); // nothing in it
    }

    [Fact]
    public async Task A_file_holding_a_whole_calendar_is_read_beyond_the_bounds_of_a_message()
    {
        var events = Enumerable.Range(0, 1200).Select(i => Event($"Event {i}", Now.AddHours(i))).ToList();
        var text = _codec.Write(ItipMethod.Publish, events);
        Assert.True(text.Length < CalendarFiles.MaxFileLength);

        var result = await _files.ImportAsync(_calendar, text, Ct);

        Assert.Equal(1200, result.Added);
    }

    [Fact]
    public async Task The_search_finds_words_anywhere_without_capitals_or_accents_one_line_per_event()
    {
        await _events.SaveAsync(Event("Réunion budget", Now.AddDays(2)) with { Location = "Salle Émeraude" }, Ct);
        await _events.SaveAsync(Event("Budget review", Now.AddDays(-5)), Ct);
        await _events.SaveAsync(Event("Weekly", Now.AddDays(-3), "FREQ=WEEKLY;COUNT=10") with { Description = "Budget figures" }, Ct);
        await _events.SaveAsync(Event("Lunch", Now.AddDays(1)) with { Attendees = [new Attendee("sophie.martin@example.org", "Sophie Martin")] }, Ct);
        var queries = new CalendarQueries(_store, _recurrence);

        var found = await queries.SearchAsync("BUDGET", Now, Ct);

        // Coming first (the weekly series by its next date), then past ones.
        Assert.Equal(["Réunion budget", "Weekly", "Budget review"], found.Select(o => o.Event.Title));
        Assert.Equal(Now.AddDays(4), found[1].Start);
        Assert.Equal(["Réunion budget"], (await queries.SearchAsync("reunion emeraude", Now, Ct)).Select(o => o.Event.Title));
        Assert.Equal(["Lunch"], (await queries.SearchAsync("sophie", Now, Ct)).Select(o => o.Event.Title));
        Assert.Empty(await queries.SearchAsync("budget lunch", Now, Ct)); // every word must be found
        Assert.Empty(await queries.SearchAsync("   ", Now, Ct));
    }
}

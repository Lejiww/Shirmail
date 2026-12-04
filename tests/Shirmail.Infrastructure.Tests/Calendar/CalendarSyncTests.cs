// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Calendar;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;
using Shirmail.Infrastructure.Calendar;
using Shirmail.Infrastructure.Storage;
using Shirmail.Infrastructure.Tests.Storage;

namespace Shirmail.Infrastructure.Tests.Calendar;

/// <summary>CalDAV synchronization against an in-memory server: discovery, both directions, conflicts.</summary>
public sealed class CalendarSyncTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDatabase _db = new();
    private readonly FakeCalDavServer _server = new("example.org", "ada", "pw");
    private readonly IcalCalendarCodec _codec = new();
    private readonly IcalRecurrenceExpander _recurrence = new();
    private Account _account = null!;
    private SqliteCalendarStore _store = null!;
    private ManageEvents _events = null!;
    private CalendarSync _sync = null!;
    private CalendarId _local;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount(); // ada@example.org, user "ada"
        await _db.Accounts.AddAsync(_account, Ct);
        _store = new SqliteCalendarStore(_db.Database);
        _events = new ManageEvents(_store, _recurrence, TimeProvider.System, NullLogger<ManageEvents>.Instance);
        var caldav = new CalDavServer(new HttpClient(_server), null, NullLogger<CalDavServer>.Instance);
        _sync = new CalendarSync(_store, _store, caldav, _codec, TestCredentials.For(new StaticVault("pw")), _events, TimeProvider.System, NullLogger<CalendarSync>.Instance);
        _local = (await new CalendarSetup(_store, NullLogger<CalendarSetup>.Instance).EnsureAsync([_account], Ct)).Single().Id;
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private static CalendarEvent Event(CalendarId calendar, string title, DateTimeOffset start) => new()
    {
        CalendarId = calendar,
        Uid = CalendarEvent.NewUid(),
        Title = title,
        Start = start,
        End = start.AddHours(1),
        TimeZone = "UTC",
        Reminders = [TimeSpan.FromMinutes(10)],
    };

    private string ServerEvent(string uid, string title, DateTimeOffset start) => _codec.Write(ItipMethod.Store, [Event(default, title, start) with { Uid = uid }]);

    private async Task<IReadOnlyList<EventOccurrence>> ShownAsync() =>
        await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Start.AddDays(-30), Start.AddDays(30), Ct);

    [Fact]
    public async Task The_first_sync_finds_the_server_sends_the_local_events_and_brings_the_server_ones()
    {
        var work = _server.AddCalendar("Work");
        work.Objects["/dav/calendars/ada/work/review.ics"] = (_server.NextETag(), ServerEvent("review@server", "Review", Start.AddDays(1)));
        _server.AddCalendar("Holidays", readOnly: true);
        await _events.SaveAsync(Event(_local, "Dentist", Start), Ct);

        var report = await _sync.SyncAsync(_account, Ct);

        Assert.Null(report.Problem);
        Assert.Equal(CalendarServerState.Found, report.State);
        Assert.Equal(1, report.Uploaded);
        // The calendar of this computer became the copy of "Work"; "Holidays" is read-only here too.
        var calendars = await _store.ListCalendarsAsync(Ct);
        Assert.Equal(["Work", "Holidays"], calendars.Select(c => c.Name));
        Assert.Equal(_local, calendars[0].Id);
        Assert.Equal(CalendarSource.CalDav, calendars[0].Source);
        Assert.True(calendars[1].IsReadOnly);
        Assert.Equal(["Dentist", "Review"], (await ShownAsync()).Select(o => o.Event.Title));
        // The event went up as a stored object: no METHOD, reminder kept, the server told not to invite.
        var (_, sent) = Assert.Single(work.Objects, o => o.Key != "/dav/calendars/ada/work/review.ics").Value;
        Assert.DoesNotContain("METHOD:", sent, StringComparison.Ordinal);
        Assert.Contains("BEGIN:VALARM", sent, StringComparison.Ordinal);
        Assert.Equal([TimeSpan.FromMinutes(10)], (await ShownAsync()).Single(o => o.Event.Title == "Dentist").Event.Reminders);
        // The login never left the provider's site.
        Assert.Equal(["example.org"], _server.LoginsSentTo);

        // After writing, the ETags are compared once more; then nothing changed: the tag says so, no event is read again.
        Assert.False((await _sync.SyncAsync(_account, Ct)).Changed);
        _server.Requests.Clear();
        var again = await _sync.SyncAsync(_account, Ct);
        Assert.False(again.Changed);
        Assert.DoesNotContain(_server.Requests, r => r.StartsWith("REPORT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Changes_go_both_ways()
    {
        var work = _server.AddCalendar("Work");
        await _sync.SyncAsync(_account, Ct);

        // Here → server: created, changed, deleted.
        var saved = (await _events.SaveAsync(Event(_local, "Lunch", Start), Ct)).Result.Event!;
        await _sync.SyncAsync(_account, Ct);
        var href = Assert.Single(work.Objects).Key;
        await _events.MoveAsync(new EventOccurrence(saved, saved.Start, saved.End), Start.AddHours(3), Start.AddHours(4), EditScope.WholeSeries, Ct);
        await _sync.SyncAsync(_account, Ct);
        Assert.Contains("DTSTART:20261105T120000Z", work.Objects[href].Data, StringComparison.Ordinal);

        // Server → here: changed, added, removed.
        work.Objects[href] = (_server.NextETag(), work.Objects[href].Data.Replace("SUMMARY:Lunch", "SUMMARY:Lunch with Sam", StringComparison.Ordinal));
        work.Objects["/dav/calendars/ada/work/new.ics"] = (_server.NextETag(), ServerEvent("new@server", "Call", Start.AddDays(2)));
        work.Tag++;
        var report = await _sync.SyncAsync(_account, Ct);
        Assert.Equal(2, report.Downloaded);
        Assert.Equal(["Lunch with Sam", "Call"], (await ShownAsync()).Select(o => o.Event.Title));

        work.Objects.Remove("/dav/calendars/ada/work/new.ics");
        work.Tag++;
        await _sync.SyncAsync(_account, Ct);
        var lunch = Assert.Single(await ShownAsync());

        await _events.DeleteAsync(lunch, EditScope.WholeSeries, Ct);
        await _sync.SyncAsync(_account, Ct);
        Assert.Empty(work.Objects);
    }

    [Fact]
    public async Task A_change_made_on_the_server_meanwhile_wins_and_nothing_is_lost_silently()
    {
        var work = _server.AddCalendar("Work");
        var saved = (await _events.SaveAsync(Event(_local, "Lunch", Start), Ct)).Result.Event!;
        await _sync.SyncAsync(_account, Ct);
        var href = Assert.Single(work.Objects).Key;

        await _events.SaveAsync(saved with { Title = "Lunch (here)" }, Ct);
        work.Objects[href] = (_server.NextETag(), work.Objects[href].Data.Replace("SUMMARY:Lunch", "SUMMARY:Lunch (server)", StringComparison.Ordinal));
        work.Tag++;

        var report = await _sync.SyncAsync(_account, Ct);

        Assert.Equal(1, report.Conflicts);
        Assert.Equal("Lunch (server)", Assert.Single(await ShownAsync()).Event.Title);
        Assert.Contains("SUMMARY:Lunch (server)", work.Objects[href].Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_without_calendar_server_keeps_the_calendar_here()
    {
        var elsewhere = new FakeCalDavServer("other.example", "ada", "pw"); // example.org has no CalDAV here
        var sync = new CalendarSync(_store, _store, new CalDavServer(new HttpClient(elsewhere), null, NullLogger<CalDavServer>.Instance), _codec,
            TestCredentials.For(new StaticVault("pw")), _events, TimeProvider.System, NullLogger<CalendarSync>.Instance);
        await _events.SaveAsync(Event(_local, "Dentist", Start), Ct);

        var report = await sync.SyncAsync(_account, Ct);

        Assert.Equal(CalendarServerState.NotFound, report.State);
        Assert.Null(report.Problem);
        var calendar = Assert.Single(await _store.ListCalendarsAsync(Ct));
        Assert.False(calendar.IsRemote);
        Assert.Single(await ShownAsync());
        Assert.Empty(elsewhere.LoginsSentTo); // nothing was sent anywhere with the password
    }

    [Fact]
    public async Task A_refused_login_is_reported_and_changes_wait()
    {
        _server.AddCalendar("Work");
        _server.Password = "changed";
        await _events.SaveAsync(Event(_local, "Dentist", Start), Ct);

        var report = await _sync.SyncAsync(_account, Ct);

        Assert.Equal(CalendarServerProblem.Unauthorized, report.Problem);
        Assert.False(Assert.Single(await _store.ListCalendarsAsync(Ct)).IsRemote);

        _server.Password = "pw";
        Assert.Null((await _sync.SyncAsync(_account, Ct)).Problem);
        Assert.Single(_server.Calendars.Values.Single().Objects);
    }

    [Theory]
    [InlineData("caldav.example.org", "example.org", true)]
    [InlineData("example.org", "example.org", true)]
    [InlineData("evil.test", "example.org", false)]
    [InlineData("example.org.evil.test", "example.org", false)]
    [InlineData("evil.co.uk", "dav.example.co.uk", false)]
    [InlineData("other.gouv.fr", "agenda.mairie.gouv.fr", false)]
    [InlineData("p42-caldav.icloud.com", "icloud.com", true)]
    public void Logins_stay_within_the_domain(string host, string scope, bool allowed) => Assert.Equal(allowed, CalDavServer.LoginAllowed(host, scope));

    [Theory]
    [InlineData("https://example.org/.well-known/caldav", "example.org", "example.org")]
    [InlineData("https://caldav.example.org/", "example.org", "example.org")]
    [InlineData("https://caldav.icloud.com/", "me.com", "icloud.com")]
    [InlineData("https://dav.example.co.uk/cal/", null, "dav.example.co.uk")]
    [InlineData("https://dav.example.co.uk/cal/", "example.org", "dav.example.co.uk")]
    public void The_domain_of_a_request_is_the_provider_the_account_or_the_host(string url, string? accountDomain, string scope) =>
        Assert.Equal(scope, CalDavServer.ScopeOf(new Uri(url), accountDomain));
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Calendar;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;
using Shirmail.Infrastructure.Calendar;
using Shirmail.Infrastructure.Storage;
using Shirmail.Infrastructure.Tests.Storage;

namespace Shirmail.Infrastructure.Tests.Calendar;

/// <summary>Microsoft calendars through Graph: conversions, and a synchronization against a fake Graph.</summary>
public sealed class GraphCalendarTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDatabase _db = new();
    private readonly FakeGraph _graph = new();
    private readonly IcalCalendarCodec _codec = new();
    private readonly IcalRecurrenceExpander _recurrence = new();
    private SqliteCalendarStore _store = null!;
    private ManageEvents _events = null!;
    private CalendarSync _sync = null!;
    private Account _account = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        _store = new SqliteCalendarStore(_db.Database);
        _events = new ManageEvents(_store, _recurrence, TimeProvider.System, NullLogger<ManageEvents>.Instance);
        var graph = new GraphCalendarServer(new HttpClient(_graph), _codec, NullLogger<GraphCalendarServer>.Instance);
        _sync = new CalendarSync(_store, _store, new GraphOnly(graph), _codec, TestCredentials.For(new StaticVault("token")), _events, TimeProvider.System, NullLogger<CalendarSync>.Instance);
        await new CalendarSetup(_store, NullLogger<CalendarSetup>.Instance).EnsureAsync([_account], Ct);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public void A_graph_event_becomes_an_event_with_its_series_and_participants()
    {
        var json = JsonNode.Parse("""
            {
              "id": "AAMk1", "@odata.etag": "W/\"1\"", "iCalUId": "040000008200E00074C5B7101A82E008",
              "subject": "Weekly review", "isAllDay": false, "isCancelled": false, "showAs": "busy",
              "body": { "contentType": "text", "content": "Figures" },
              "location": { "displayName": "Room 2" },
              "start": { "dateTime": "2026-11-02T08:00:00.0000000", "timeZone": "UTC" },
              "end": { "dateTime": "2026-11-02T09:00:00.0000000", "timeZone": "UTC" },
              "originalStartTimeZone": "Romance Standard Time",
              "isReminderOn": true, "reminderMinutesBeforeStart": 15,
              "organizer": { "emailAddress": { "name": "Ada", "address": "ada@example.org" } },
              "attendees": [ { "type": "required", "status": { "response": "accepted" }, "emailAddress": { "name": "Sam", "address": "sam@example.org" } },
                             { "type": "optional", "status": { "response": "none" }, "emailAddress": { "name": "Bob", "address": "bob@example.org" } } ],
              "recurrence": { "pattern": { "type": "weekly", "interval": 1, "daysOfWeek": [ "monday", "wednesday" ] },
                              "range": { "type": "numbered", "startDate": "2026-11-02", "numberOfOccurrences": 10 } }
            }
            """)!.AsObject();

        var item = GraphCalendarServer.FromGraph(json)!;

        Assert.Equal(("040000008200E00074C5B7101A82E008", "Weekly review", "Room 2", "Figures"), (item.Uid, item.Title, item.Location, item.Description));
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 8, 0, 0, TimeSpan.Zero), item.Start);
        Assert.Equal("Europe/Paris", item.TimeZone);
        Assert.Equal("FREQ=WEEKLY;BYDAY=MO,WE;COUNT=10", item.RecurrenceRule);
        Assert.Equal([TimeSpan.FromMinutes(15)], item.Reminders);
        Assert.Equal("ada@example.org", item.Organizer!.Email);
        Assert.Equal(ParticipationStatus.Accepted, item.Attendees.Single(a => a.Is("sam@example.org")).Status);
        Assert.Equal(AttendeeRole.Optional, item.Attendees.Single(a => a.Is("bob@example.org")).Role);
    }

    [Theory]
    [InlineData("FREQ=DAILY;INTERVAL=2", "daily")]
    [InlineData("FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR", "weekly")]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=5", "absoluteMonthly")]
    [InlineData("FREQ=MONTHLY;BYDAY=-1FR", "relativeMonthly")]
    [InlineData("FREQ=YEARLY", "absoluteYearly")]
    public void Common_repetitions_go_to_graph_and_back(string rule, string type)
    {
        var item = new CalendarEvent { CalendarId = default, Uid = "x", Title = "T", Start = Start, End = Start.AddHours(1), TimeZone = "UTC", RecurrenceRule = rule };

        var recurrence = GraphCalendarServer.Pattern(rule, item)!;

        Assert.Equal(type, (string?)recurrence["pattern"]!["type"]);
        var back = GraphCalendarServer.Rule(recurrence, Start, "UTC")!;
        Assert.Equal(_recurrence.Occurrences(item, Start, Start.AddYears(2)).Take(20), _recurrence.Occurrences(item with { RecurrenceRule = back }, Start, Start.AddYears(2)).Take(20));
    }

    [Fact]
    public async Task Microsoft_calendars_are_synchronized_through_graph()
    {
        var local = (await _store.ListCalendarsAsync(Ct)).Single();
        await _events.SaveAsync(new CalendarEvent { CalendarId = local.Id, Uid = CalendarEvent.NewUid(), Title = "Dentist", Start = Start, End = Start.AddHours(1), TimeZone = "UTC" }, Ct);
        _graph.Events["E1"] = Event("E1", "Review", Start.AddDays(1));

        var report = await _sync.SyncAsync(_account, Ct);

        Assert.Null(report.Problem);
        var calendar = (await _store.ListCalendarsAsync(Ct)).Single();
        Assert.Equal((CalendarSource.Microsoft, "Calendar"), (calendar.Source, calendar.Name));
        Assert.Contains(_graph.Events.Values, e => (string?)e["subject"] == "Dentist"); // sent with POST
        Assert.All(_graph.Requests, r => Assert.StartsWith("https://graph.microsoft.com/v1.0/me/", r, StringComparison.Ordinal));
        Assert.Equal("Bearer", _graph.LastScheme);

        await _sync.SyncAsync(_account, Ct); // Graph's own copy of "Dentist" replaces the one sent
        var shown = await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Start.AddDays(-1), Start.AddDays(5), Ct);
        Assert.Equal(["Dentist", "Review"], shown.Select(o => o.Event.Title));

        // Changed here, sent with PATCH and the ETag; removed on Microsoft's side, removed here.
        var review = shown.Single(o => o.Event.Title == "Review");
        await _events.SaveAsync(review.Event with { Title = "Review (moved)" }, Ct);
        await _sync.SyncAsync(_account, Ct);
        Assert.Equal("Review (moved)", (string?)_graph.Events["E1"]["subject"]);
        _graph.Events.Remove("E1");
        await _sync.SyncAsync(_account, Ct);
        Assert.Equal(["Dentist"], (await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Start.AddDays(-1), Start.AddDays(5), Ct)).Select(o => o.Event.Title));
    }

    [Fact]
    public async Task A_series_comes_with_its_dates_changed_and_removed_in_outlook()
    {
        var first = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date.AddDays(1).AddHours(9), TimeSpan.Zero);
        var series = Event("S1", "Stand-up", first);
        series["type"] = "seriesMaster";
        series["recurrence"] = new JsonObject
        {
            ["pattern"] = new JsonObject { ["type"] = "daily", ["interval"] = 1 },
            ["range"] = new JsonObject { ["type"] = "numbered", ["startDate"] = first.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ["numberOfOccurrences"] = 5 },
        };
        _graph.Events["S1"] = series;
        JsonObject Instance(int day, string type, DateTimeOffset? start = null, string subject = "Stand-up")
        {
            var instance = Event($"S1-{day}", subject, start ?? first.AddDays(day));
            instance["type"] = type;
            instance["originalStart"] = first.AddDays(day).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
            return instance;
        }

        // Day 1 moved to the afternoon and renamed, day 2 removed in Outlook.
        _graph.Instances["S1"] = [Instance(0, "occurrence"), Instance(1, "exception", first.AddDays(1).AddHours(6), "Stand-up (afternoon)"), Instance(3, "occurrence"), Instance(4, "occurrence")];

        await _sync.SyncAsync(_account, Ct);

        var shown = await new CalendarQueries(_store, _recurrence).OccurrencesAsync(first.AddDays(-1), first.AddDays(7), Ct);
        Assert.Equal(
            [(first, "Stand-up"), (first.AddDays(1).AddHours(6), "Stand-up (afternoon)"), (first.AddDays(3), "Stand-up"), (first.AddDays(4), "Stand-up")],
            shown.Select(o => (o.Start, o.Event.Title)));
        Assert.Contains(_graph.Requests, r => r.Contains("/events/S1/instances?startDateTime=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_event_created_here_takes_the_address_and_uid_graph_gives_it_and_can_be_moved_and_deleted()
    {
        var local = (await _store.ListCalendarsAsync(Ct)).Single();
        await _events.SaveAsync(new CalendarEvent { CalendarId = local.Id, Uid = CalendarEvent.NewUid(), Title = "Dentist", Start = Start, End = Start.AddHours(1), TimeZone = "UTC" }, Ct);
        await _sync.SyncAsync(_account, Ct);

        // At once, before any download: the event here is Graph's (its UID), not a copy waiting to be replaced.
        var created = Assert.Single(_graph.Events);
        var shown = Assert.Single(await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Start.AddDays(-1), Start.AddDays(5), Ct));
        Assert.Equal((string?)created.Value["iCalUId"], shown.Event.Uid);

        // Moved: PATCH of the same event, never a second POST (no duplicate in Outlook).
        await _events.MoveAsync(shown, Start.AddHours(2), Start.AddHours(3), EditScope.WholeSeries, Ct);
        await _sync.SyncAsync(_account, Ct);
        await _sync.SyncAsync(_account, Ct);
        Assert.Single(_graph.Events);
        Assert.Single(await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Start.AddDays(-1), Start.AddDays(5), Ct));

        // Deleted here: gone on Microsoft's side too.
        shown = Assert.Single(await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Start.AddDays(-1), Start.AddDays(5), Ct));
        Assert.NotNull(await _events.DeleteAsync(shown, EditScope.WholeSeries, Ct));
        await _sync.SyncAsync(_account, Ct);
        Assert.Empty(_graph.Events);
        Assert.Empty(await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Start.AddDays(-1), Start.AddDays(5), Ct));
    }

    private static JsonObject Event(string id, string subject, DateTimeOffset start) => new()
    {
        ["id"] = id,
        ["iCalUId"] = $"uid-{id}",
        ["subject"] = subject,
        ["isAllDay"] = false,
        ["start"] = new JsonObject { ["dateTime"] = start.UtcDateTime.ToString("s", System.Globalization.CultureInfo.InvariantCulture), ["timeZone"] = "UTC" },
        ["end"] = new JsonObject { ["dateTime"] = start.AddHours(1).UtcDateTime.ToString("s", System.Globalization.CultureInfo.InvariantCulture), ["timeZone"] = "UTC" },
    };

    /// <summary>Graph only, as the router gives Microsoft accounts (the test account is a password account).</summary>
    private sealed class GraphOnly(GraphCalendarServer graph) : ICalendarServer
    {
        public Task<Uri?> DiscoverAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken) => graph.DiscoverAsync(account, credentials, cancellationToken);

        public Task<IReadOnlyList<RemoteCalendar>> ListCalendarsAsync(Uri home, MailCredentials credentials, CancellationToken cancellationToken) => graph.ListCalendarsAsync(home, credentials, cancellationToken);

        public Task<IReadOnlyList<RemoteObject>> ListObjectsAsync(Uri calendar, MailCredentials credentials, CancellationToken cancellationToken) => graph.ListObjectsAsync(calendar, credentials, cancellationToken);

        public Task<IReadOnlyList<RemoteObject>> GetObjectsAsync(Uri calendar, IReadOnlyList<Uri> hrefs, MailCredentials credentials, CancellationToken cancellationToken) => graph.GetObjectsAsync(calendar, hrefs, credentials, cancellationToken);

        public Task<RemoteWrite> PutAsync(Uri href, string data, string? etag, MailCredentials credentials, CancellationToken cancellationToken) => graph.PutAsync(href, data, etag, credentials, cancellationToken);

        public Task DeleteAsync(Uri href, string? etag, MailCredentials credentials, CancellationToken cancellationToken) => graph.DeleteAsync(href, etag, credentials, cancellationToken);
    }

    /// <summary>One calendar, its events by id, each with an ETag that changes at every write.</summary>
    private sealed class FakeGraph : HttpMessageHandler
    {
        private const string Calendar = "https://graph.microsoft.com/v1.0/me/calendars/CAL1/";
        private int _version;

        public Dictionary<string, JsonObject> Events { get; } = new(StringComparer.Ordinal);

        /// <summary>The occurrences Graph lists for a series, by the series' id.</summary>
        public Dictionary<string, List<JsonObject>> Instances { get; } = new(StringComparer.Ordinal);

        public List<string> Requests { get; } = [];

        public string? LastScheme { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            LastScheme = request.Headers.Authorization?.Scheme;
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))!.AsObject();
            foreach (var item in Events.Values.Where(e => e["@odata.etag"] is null))
            {
                item["@odata.etag"] = $"W/\"{++_version}\"";
            }

            if (request.Method == HttpMethod.Get && url.StartsWith("https://graph.microsoft.com/v1.0/me/calendars?", StringComparison.Ordinal))
            {
                return Json(new JsonObject { ["value"] = new JsonArray(new JsonObject { ["id"] = "CAL1", ["name"] = "Calendar", ["canEdit"] = true }) });
            }

            if (request.Method == HttpMethod.Get && url.StartsWith(Calendar + "events?", StringComparison.Ordinal))
            {
                return Json(new JsonObject { ["value"] = new JsonArray([.. Events.Values.Select(e => (JsonNode)new JsonObject { ["id"] = (string?)e["id"], ["@odata.etag"] = (string?)e["@odata.etag"] })]) });
            }

            if (request.Method == HttpMethod.Post && url == Calendar + "events")
            {
                var id = $"N{++_version}";
                body!["id"] = id;
                body["iCalUId"] = $"uid-{id}";
                body["@odata.etag"] = $"W/\"{++_version}\"";
                Events[id] = body;
                return Json(body, HttpStatusCode.Created);
            }

            if (request.Method == HttpMethod.Get && url.StartsWith(Calendar + "events/", StringComparison.Ordinal) && url.Contains("/instances?", StringComparison.Ordinal))
            {
                var seriesId = Uri.UnescapeDataString(url[(Calendar.Length + 7)..url.IndexOf("/instances?", StringComparison.Ordinal)]);
                return Json(new JsonObject { ["value"] = new JsonArray([.. Instances.GetValueOrDefault(seriesId, []).Select(i => i.DeepClone())]) });
            }

            var eventId = url.StartsWith(Calendar + "events/", StringComparison.Ordinal) ? Uri.UnescapeDataString(url[(Calendar.Length + 7)..]) : null;
            if (eventId is null || !Events.TryGetValue(eventId, out var current))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Headers.TryGetValues("If-Match", out var match) && match.First() != (string?)current["@odata.etag"])
            {
                return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
            }

            if (request.Method == HttpMethod.Get)
            {
                return Json(current);
            }

            if (request.Method == HttpMethod.Patch)
            {
                foreach (var (key, value) in body!.ToList())
                {
                    current[key] = value?.DeepClone();
                }

                current["@odata.etag"] = $"W/\"{++_version}\"";
                return Json(current);
            }

            Events.Remove(eventId);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private static HttpResponseMessage Json(JsonObject json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}

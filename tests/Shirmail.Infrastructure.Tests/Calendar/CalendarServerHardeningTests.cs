// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Calendar;
using Shirmail.Domain.Calendar;
using Shirmail.Infrastructure.Calendar;

namespace Shirmail.Infrastructure.Tests.Calendar;

/// <summary>Calendar servers are untrusted: the login, the size of the answers, their format and the conversions.</summary>
public sealed class CalendarServerHardeningTests
{
    private static readonly MailCredentials Login = new("ada", "secret");
    private static readonly DateTimeOffset Start = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Answers each request with a function, and records the hosts and whether they got the login.</summary>
    private sealed class Scripted(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Host, bool WithLogin)> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add((request.RequestUri!.Host, request.Headers.Authorization is not null));
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Challenge()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.ParseAdd("Basic realm=\"dav\"");
        return response;
    }

    private static HttpResponseMessage Redirect(string to)
    {
        var response = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
        response.Headers.Location = new Uri(to);
        return response;
    }

    private static HttpResponseMessage MultiStatus() =>
        new((HttpStatusCode)207) { Content = new StringContent("<d:multistatus xmlns:d=\"DAV:\"/>", Encoding.UTF8, "application/xml") };

    private static CalDavServer CalDav(HttpMessageHandler handler) => new(new HttpClient(handler), null, NullLogger<CalDavServer>.Instance);

    [Fact]
    public async Task The_login_never_follows_a_redirect_to_another_domain_under_the_same_public_suffix()
    {
        var handler = new Scripted(request => request.RequestUri!.Host switch
        {
            "dav.example.co.uk" when request.Headers.Authorization is null => Challenge(),
            "dav.example.co.uk" => Redirect("https://evil.co.uk/cal/"),
            _ => Challenge(),
        });

        var error = await Assert.ThrowsAsync<CalendarServerException>(() => CalDav(handler).ListCalendarsAsync(new Uri("https://dav.example.co.uk/cal/"), Login, Ct));

        Assert.Equal(CalendarServerProblem.Protocol, error.Problem); // the login was not sent there: it was not refused either
        Assert.Contains(handler.Seen, s => s.Host == "evil.co.uk");
        Assert.DoesNotContain(handler.Seen, s => s.Host == "evil.co.uk" && s.WithLogin);
    }

    [Fact]
    public async Task The_login_goes_only_to_the_host_that_asked_for_it()
    {
        var handler = new Scripted(request => (request.RequestUri!.Host, request.Headers.Authorization is not null) switch
        {
            ("example.org", false) => Challenge(),
            ("example.org", true) => Redirect("https://cal.example.org/dav/"),
            ("cal.example.org", false) => Challenge(),
            _ => MultiStatus(),
        });

        Assert.Empty(await CalDav(handler).ListCalendarsAsync(new Uri("https://example.org/dav/"), Login, Ct));

        Assert.Equal(
            [("example.org", false), ("example.org", true), ("cal.example.org", false), ("cal.example.org", true)],
            handler.Seen);
    }

    private static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    private static HttpResponseMessage RedirectPath(HttpRequestMessage request, string path) => Redirect(new Uri(request.RequestUri!, path).AbsoluteUri);

    private static HttpResponseMessage Home() => new((HttpStatusCode)207)
    {
        Content = new StringContent(
            """
            <d:multistatus xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"><d:response><d:href>/</d:href><d:propstat>
            <d:prop><c:calendar-home-set><d:href>/home/ada/</d:href></c:calendar-home-set></d:prop><d:status>HTTP/1.1 200 OK</d:status>
            </d:propstat></d:response></d:multistatus>
            """, Encoding.UTF8, "application/xml"),
    };

    private static Task<Uri?> DiscoverAsync(HttpMessageHandler handler) => CalDav(handler).DiscoverAsync(Storage.TempDatabase.NewAccount(), Login, Ct); // ada@example.org

    [Fact]
    public async Task A_web_site_protected_as_a_whole_never_gets_the_login_and_is_not_a_calendar_server()
    {
        // example.org leads to its www host, which asks for a login at any address.
        var handler = new Scripted(request => request.RequestUri!.Host switch
        {
            "example.org" => Redirect($"https://www.example.org{request.RequestUri.AbsolutePath}"),
            "www.example.org" => Challenge(),
            _ => Status(HttpStatusCode.NotFound),
        });

        Assert.Null(await DiscoverAsync(handler));

        Assert.Contains(handler.Seen, s => s.Host == "www.example.org");
        Assert.DoesNotContain(handler.Seen, s => s.WithLogin);
    }

    [Fact]
    public async Task A_web_site_that_leads_every_address_to_its_login_page_never_gets_the_login()
    {
        var handler = new Scripted(request => request.RequestUri!.AbsolutePath == "/login" ? Challenge() : RedirectPath(request, "/login"));

        Assert.Null(await DiscoverAsync(handler));

        Assert.DoesNotContain(handler.Seen, s => s.WithLogin);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_web_site_that_turns_the_question_away_did_not_refuse_the_login(HttpStatusCode answer)
    {
        var handler = new Scripted(_ => Status(answer));

        Assert.Null(await DiscoverAsync(handler));

        Assert.DoesNotContain(handler.Seen, s => s.WithLogin);
    }

    /// <summary>How calendar servers answer somebody without a login, at their own address and at a made-up one.</summary>
    [Theory]
    [InlineData("/dav/", HttpStatusCode.NotFound, false)] // leads to its service, knows no other address
    [InlineData("/", HttpStatusCode.Unauthorized, false)] // leads to its service, asks for the login everywhere
    [InlineData(null, HttpStatusCode.BadRequest, false)] // asks for the login at once, turns the made-up address away
    [InlineData(null, HttpStatusCode.Unauthorized, true)] // asks for the login everywhere, and names itself
    public async Task A_calendar_server_is_told_from_a_protected_site_and_gets_the_login(string? service, HttpStatusCode elsewhere, bool namesItself)
    {
        var handler = new Scripted(request =>
        {
            if (request.RequestUri!.Host != "example.org")
            {
                return Status(HttpStatusCode.NotFound);
            }

            var path = request.RequestUri.AbsolutePath;
            if (path == "/.well-known/caldav" && service is not null)
            {
                return RedirectPath(request, service);
            }

            if (request.Headers.Authorization is not null)
            {
                return Home();
            }

            var answer = path == CalDavServer.MadeUpPath && elsewhere != HttpStatusCode.Unauthorized ? Status(elsewhere) : Challenge();
            if (namesItself)
            {
                answer.Headers.Add("DAV", "1, 3, calendar-access");
            }

            return answer;
        });

        Assert.Equal(new Uri("https://example.org/home/ada/"), await DiscoverAsync(handler));

        Assert.All(handler.Seen.Where(s => s.WithLogin), s => Assert.Equal("example.org", s.Host));
    }

    [Fact]
    public async Task A_search_nobody_answers_is_not_an_absence_of_calendar_server()
    {
        var error = await Assert.ThrowsAsync<CalendarServerException>(() => DiscoverAsync(new Scripted(_ => throw new HttpRequestException("No route to host"))));
        Assert.Equal(CalendarServerProblem.Unreachable, error.Problem);

        // The domain answered: a mail server without a web site changes nothing.
        Assert.Null(await DiscoverAsync(new Scripted(request =>
            request.RequestUri!.Host == "example.org" ? Status(HttpStatusCode.NotFound) : throw new HttpRequestException("Connection refused"))));
    }

    /// <summary>A body without a length, larger than any answer of a calendar server.</summary>
    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)'a', offset, count);
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task An_endless_answer_is_refused_once_its_size_passes_the_limit()
    {
        var handler = new Scripted(_ => new HttpResponseMessage((HttpStatusCode)207) { Content = new StreamContent(new EndlessStream()) });

        var error = await Assert.ThrowsAsync<CalendarServerException>(() => CalDav(handler).ListCalendarsAsync(new Uri("https://caldav.icloud.com/"), Login, Ct));

        Assert.Equal(CalendarServerProblem.Protocol, error.Problem);
    }

    private static GraphCalendarServer Graph(HttpMessageHandler handler) => new(new HttpClient(handler), new IcalCalendarCodec(), NullLogger<GraphCalendarServer>.Instance);

    private static HttpResponseMessage Json(JsonNode json) => new(HttpStatusCode.OK) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

    [Fact]
    public async Task An_answer_of_graph_that_is_not_json_is_a_protocol_problem()
    {
        var handler = new Scripted(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>maintenance</html>", Encoding.UTF8, "text/html") });

        var error = await Assert.ThrowsAsync<CalendarServerException>(() => Graph(handler).ListCalendarsAsync(GraphCalendarServer.Root, Login, Ct));

        Assert.Equal(CalendarServerProblem.Protocol, error.Problem);
    }

    [Fact]
    public async Task A_list_longer_than_the_pages_read_is_an_error_not_a_list_cut_short()
    {
        var page = 0;
        var handler = new Scripted(_ => Json(new JsonObject
        {
            ["value"] = new JsonArray(new JsonObject { ["id"] = $"E{++page}", ["@odata.etag"] = "W/\"1\"" }),
            ["@odata.nextLink"] = $"https://graph.microsoft.com/v1.0/me/calendars/CAL1/events?page={page}",
        }));

        var error = await Assert.ThrowsAsync<CalendarServerException>(() => Graph(handler).ListObjectsAsync(new Uri("https://graph.microsoft.com/v1.0/me/calendars/CAL1/"), Login, Ct));

        Assert.Equal(CalendarServerProblem.Protocol, error.Problem);
        Assert.Equal(GraphCalendarServer.MaxPages, page);
    }

    /// <summary>One Graph event with an HTML body; records the PATCH bodies.</summary>
    private sealed class HtmlEvent : HttpMessageHandler
    {
        public JsonObject Current { get; } = new()
        {
            ["id"] = "E1",
            ["@odata.etag"] = "W/\"1\"",
            ["subject"] = "Review",
            ["body"] = new JsonObject { ["contentType"] = "html", ["content"] = "<p><b>Agenda</b>: figures</p>" },
            ["bodyPreview"] = "Agenda: figures",
        };

        public List<JsonObject> Patches { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Patch)
            {
                var patch = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
                Patches.Add(patch);
                foreach (var (key, value) in patch.ToList())
                {
                    Current[key] = value?.DeepClone();
                }
            }

            return Json(Current.DeepClone());
        }
    }

    private static string Ical(string description) => new IcalCalendarCodec().Write(ItipMethod.Store, [new CalendarEvent
    {
        CalendarId = default, Uid = "uid-E1", Title = "Review (moved)", Description = description, Start = Start, End = Start.AddHours(1), TimeZone = "UTC",
    }]);

    [Fact]
    public async Task A_change_made_here_keeps_the_html_description_of_graph_unless_the_description_was_changed()
    {
        var handler = new HtmlEvent();
        var graph = Graph(handler);
        var href = new Uri("https://graph.microsoft.com/v1.0/me/calendars/CAL1/events/E1");

        await graph.PutAsync(href, Ical("Agenda: figures"), "W/\"1\"", Login, Ct);

        Assert.False(handler.Patches[^1].ContainsKey("body"));
        Assert.Equal("<p><b>Agenda</b>: figures</p>", (string?)handler.Current["body"]!["content"]);
        Assert.Equal("Review (moved)", (string?)handler.Current["subject"]);

        await graph.PutAsync(href, Ical("New agenda"), "W/\"1\"", Login, Ct);

        Assert.Equal("New agenda", (string?)handler.Patches[^1]["body"]!["content"]);
    }

    [Theory]
    [InlineData("FREQ=MONTHLY;BYDAY=-2MO")]
    [InlineData("FREQ=MONTHLY;BYDAY=5FR")]
    [InlineData("FREQ=WEEKLY;BYDAY=XX")]
    [InlineData("FREQ=MONTHLY;BYDAY=+1")]
    public void A_rule_graph_cannot_hold_gives_no_pattern_instead_of_a_wrong_one(string rule)
    {
        var item = new CalendarEvent { CalendarId = default, Uid = "x", Title = "T", Start = Start, End = Start.AddHours(1), TimeZone = "UTC", RecurrenceRule = rule };

        Assert.Null(GraphCalendarServer.Pattern(rule, item));
    }

    [Fact]
    public void A_rule_that_cannot_be_read_shows_the_first_date_only()
    {
        var series = new CalendarEvent { CalendarId = default, Uid = "x", Title = "T", Start = Start, End = Start.AddHours(1), TimeZone = "UTC", RecurrenceRule = "FREQ=;;INTERVAL=abc" };

        Assert.Equal([Start], new IcalRecurrenceExpander().Occurrences(series, Start.AddDays(-1), Start.AddDays(30)));
    }
}

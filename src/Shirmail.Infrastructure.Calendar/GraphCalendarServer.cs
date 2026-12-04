// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Calendar;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;

namespace Shirmail.Infrastructure.Calendar;

/// <summary>
/// Microsoft calendars (Outlook.com, Microsoft 365) through Microsoft Graph, which has no CalDAV.
/// Seen by the synchronization as a calendar server like the others: an event is an object (its Graph URL), its
/// version the Graph ETag, its text iCalendar converted here from and to Graph's JSON. Graph sends the
/// invitations of the meetings it holds itself. Answers are read within a size, and a list longer than
/// <see cref="MaxPages"/> pages is an error rather than a list cut short.
/// </summary>
public sealed partial class GraphCalendarServer : ICalendarServer
{
    public static readonly Uri Root = new("https://graph.microsoft.com/v1.0/me/");

    private const int PageSize = 200;

    /// <summary>Pages read at most for one list (10 000 events).</summary>
    public const int MaxPages = 50;

    private static readonly string[] Days = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];
    private static readonly string[] IcalDays = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];
    private static readonly string[] Indexes = ["first", "second", "third", "fourth", "last"];

    private readonly HttpClient _http;
    private readonly ICalendarCodec _codec;
    private readonly ILogger<GraphCalendarServer> _logger;

    public GraphCalendarServer(HttpClient http, ICalendarCodec codec, ILogger<GraphCalendarServer> logger)
    {
        _http = http;
        _codec = codec;
        _logger = logger;
    }

    public static bool Handles(Uri url) => url.Host.Equals(Root.Host, StringComparison.OrdinalIgnoreCase);

    public async Task<Uri?> DiscoverAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, new Uri(Root, "calendars?$top=1&$select=id"), null, null, credentials, cancellationToken).ConfigureAwait(false);
        Check(response, allowNotFound: false);
        return Root;
    }

    public async Task<IReadOnlyList<RemoteCalendar>> ListCalendarsAsync(Uri home, MailCredentials credentials, CancellationToken cancellationToken)
    {
        var result = new List<RemoteCalendar>();
        await foreach (var item in PagesAsync(new Uri(Root, "calendars?$select=id,name,canEdit,hexColor&$top=100"), credentials, cancellationToken).ConfigureAwait(false))
        {
            if ((string?)item["id"] is not { Length: > 0 } id)
            {
                continue;
            }

            result.Add(new RemoteCalendar(new Uri(Root, $"calendars/{Uri.EscapeDataString(id)}/"), (string?)item["name"] ?? id, !((bool?)item["canEdit"] ?? true))
            {
                Color = (string?)item["hexColor"] is { Length: > 0 } color ? color : null,
            });
        }

        return result;
    }

    public async Task<IReadOnlyList<RemoteObject>> ListObjectsAsync(Uri calendar, MailCredentials credentials, CancellationToken cancellationToken)
    {
        var result = new List<RemoteObject>();
        await foreach (var item in PagesAsync(new Uri(calendar, $"events?$select=id&$top={PageSize}"), credentials, cancellationToken).ConfigureAwait(false))
        {
            if ((string?)item["id"] is { Length: > 0 } id)
            {
                result.Add(new RemoteObject(new Uri(calendar, $"events/{Uri.EscapeDataString(id)}"), (string?)item["@odata.etag"] ?? string.Empty));
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<RemoteObject>> GetObjectsAsync(Uri calendar, IReadOnlyList<Uri> hrefs, MailCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hrefs);
        var result = new List<RemoteObject>();
        foreach (var href in hrefs)
        {
            using var response = await SendAsync(HttpMethod.Get, href, null, null, credentials, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound)
            {
                continue;
            }

            Check(response, allowNotFound: false);
            var json = await BoundedContent.ReadJsonAsync(response.Content, cancellationToken).ConfigureAwait(false);
            if (json is JsonObject item && FromGraph(item) is { } converted)
            {
                IReadOnlyList<CalendarEvent> events = (string?)item["type"] == "seriesMaster" && converted.RecurrenceRule is not null
                    ? await SeriesAsync(href, converted, credentials, cancellationToken).ConfigureAwait(false)
                    : [converted];
                result.Add(new RemoteObject(href, (string?)item["@odata.etag"] ?? string.Empty, _codec.Write(ItipMethod.Store, events)));
            }
        }

        return result;
    }

    public async Task<RemoteWrite> PutAsync(Uri href, string data, string? etag, MailCredentials credentials, CancellationToken cancellationToken)
    {
        if (_codec.Read(data, default)?.Main is not { } item)
        {
            throw new CalendarServerException(CalendarServerProblem.Protocol, "nothing to write");
        }

        // An event never written to Graph has a name chosen here (its UID): Graph gives it its own address.
        var creating = string.IsNullOrEmpty(etag) || href.AbsoluteUri.EndsWith(".ics", StringComparison.OrdinalIgnoreCase);
        var url = creating ? new Uri(new Uri(href, "./"), "events") : href;

        // Shirmail shows the text of an HTML description: the body is written only when that text was changed here,
        // so that the formatted description kept by Graph is not replaced by its preview.
        var withBody = creating || !await SameDescriptionAsync(href, item.Description, credentials, cancellationToken).ConfigureAwait(false);
        var body = ToGraph(item, withBody).ToJsonString();
        using var response = await SendAsync(creating ? HttpMethod.Post : HttpMethod.Patch, url, body, creating ? null : etag, credentials, cancellationToken).ConfigureAwait(false);
        Check(response, allowNotFound: false);
        var saved = await BoundedContent.ReadJsonAsync(response.Content, cancellationToken).ConfigureAwait(false);
        var newTag = (string?)saved?["@odata.etag"];
        // Created: Graph chose the event's address and its UID; Shirmail takes both.
        return creating && (string?)saved?["id"] is { Length: > 0 } id
            ? new RemoteWrite(newTag, new Uri(new Uri(href, "./"), $"events/{Uri.EscapeDataString(id)}"), (string?)saved?["iCalUId"])
            : new RemoteWrite(newTag);
    }

    public async Task DeleteAsync(Uri href, string? etag, MailCredentials credentials, CancellationToken cancellationToken)
    {
        if (href.AbsoluteUri.EndsWith(".ics", StringComparison.OrdinalIgnoreCase))
        {
            return; // never written to Graph
        }

        using var response = await SendAsync(HttpMethod.Delete, href, null, etag, credentials, cancellationToken).ConfigureAwait(false);
        Check(response, allowNotFound: true);
    }

    /// <summary>How far back the dates of a series are read from Graph.</summary>
    public static readonly TimeSpan SeriesPast = TimeSpan.FromDays(366);

    /// <summary>How far ahead the dates of a series are read from Graph.</summary>
    public static readonly TimeSpan SeriesAhead = TimeSpan.FromDays(2 * 366);

    private static readonly IcalRecurrenceExpander Expander = new();

    /// <summary>
    /// A series with its dates changed in Outlook (each its own event, with the original start as RECURRENCE-ID) and
    /// its dates removed (EXDATE), read from the occurrences Graph lists between <see cref="SeriesPast"/> and
    /// <see cref="SeriesAhead"/>. A date the rule gives and Graph does not list was removed. Dates outside that
    /// window are left as the rule gives them.
    /// </summary>
    private async Task<IReadOnlyList<CalendarEvent>> SeriesAsync(Uri href, CalendarEvent series, MailCredentials credentials, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var from = series.Start > now - SeriesPast ? series.Start : now - SeriesPast;
        var to = now + SeriesAhead;
        if (to <= from)
        {
            return [series];
        }

        var url = new Uri($"{href.AbsoluteUri}/instances?startDateTime={Stamp(from)}&endDateTime={Stamp(to)}&$top={PageSize}");
        var listed = new HashSet<DateTimeOffset>();
        var changed = new List<CalendarEvent>();
        await foreach (var instance in PagesAsync(url, credentials, cancellationToken).ConfigureAwait(false))
        {
            if (OriginalStart(instance, series) is not { } original)
            {
                return [series]; // Graph did not say which date this is: the series is kept as its rule gives it
            }

            listed.Add(original);
            if ((string?)instance["type"] == "exception" && FromGraph(instance) is { } moved)
            {
                changed.Add(moved with { Uid = series.Uid, RecurrenceRule = null, RecurrenceId = original });
            }
        }

        var removed = Expander.Occurrences(series, from, to)
            .Where(date => date >= from && !listed.Contains(date))
            .ToList();
        if (removed.Count >= IcalRecurrenceExpander.MaxOccurrences - 1)
        {
            return [series]; // too many dates to tell
        }

        return [series with { ExceptionDates = [.. series.ExceptionDates, .. removed] }, .. changed];

        static string Stamp(DateTimeOffset instant) => Uri.EscapeDataString(instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The start an occurrence had in the series (Graph's originalStart); for a whole-day series, that day, read in
    /// the series' time zone (Graph gives its midnight there, which may be the evening before in UTC).
    /// </summary>
    private static DateTimeOffset? OriginalStart(JsonObject instance, CalendarEvent series)
    {
        if (!DateTimeOffset.TryParse((string?)instance["originalStart"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var original))
        {
            return null;
        }

        if (!series.IsAllDay)
        {
            return original.ToUniversalTime();
        }

        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(series.TimeZone, out var z) ? z : TimeZoneInfo.Utc;
        return new DateTimeOffset(TimeZoneInfo.ConvertTime(original, zone).Date, TimeSpan.Zero);
    }

    /// <summary>Whether the event on Graph has this description, as Shirmail reads it (text, or the preview of HTML).</summary>
    private async Task<bool> SameDescriptionAsync(Uri href, string description, MailCredentials credentials, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, href, null, null, credentials, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return false; // the PATCH that follows reports the problem
        }

        return await BoundedContent.ReadJsonAsync(response.Content, cancellationToken).ConfigureAwait(false) is JsonObject current
            && string.Equals(Normalized(DescriptionOf(current)), Normalized(description), StringComparison.Ordinal);

        static string Normalized(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
    }

    /// <summary>The description of a Graph event as Shirmail shows it: its text, or the preview of an HTML body.</summary>
    private static string DescriptionOf(JsonObject item) =>
        (string?)item["body"]?["contentType"] == "html" ? (string?)item["bodyPreview"] ?? string.Empty : (string?)item["body"]?["content"] ?? string.Empty;

    /// <summary>A Graph event as an event of Shirmail; null for what is not one (an occurrence alone, a bad item).</summary>
    internal static CalendarEvent? FromGraph(JsonObject item)
    {
        var uid = (string?)item["iCalUId"] ?? (string?)item["id"];
        if (string.IsNullOrWhiteSpace(uid) || item["start"] is not JsonObject start || item["end"] is not JsonObject end)
        {
            return null;
        }

        var allDay = (bool?)item["isAllDay"] ?? false;
        var zone = Iana((string?)item["originalStartTimeZone"] ?? (string?)start["timeZone"]);
        if (Instant(start, allDay) is not { } from || Instant(end, allDay) is not { } to)
        {
            return null;
        }

        var reminders = (bool?)item["isReminderOn"] == true && (int?)item["reminderMinutesBeforeStart"] is int minutes and >= 0 and <= 40_320
            ? new[] { TimeSpan.FromMinutes(minutes) }
            : [];
        var organizer = item["organizer"]?["emailAddress"] is JsonObject o && (string?)o["address"] is { Length: > 0 } organizerAddress
            ? new Attendee(organizerAddress, (string?)o["name"] ?? string.Empty) { Status = ParticipationStatus.Accepted }
            : null;
        var attendees = (item["attendees"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(a => (string?)a["emailAddress"]?["address"] is { Length: > 0 })
            .Select(a => new Attendee((string)a["emailAddress"]!["address"]!, (string?)a["emailAddress"]?["name"] ?? string.Empty)
            {
                Role = (string?)a["type"] == "optional" ? AttendeeRole.Optional : AttendeeRole.Required,
                Status = ((string?)a["status"]?["response"]) switch
                {
                    "accepted" or "organizer" => ParticipationStatus.Accepted,
                    "tentativelyAccepted" => ParticipationStatus.Tentative,
                    "declined" => ParticipationStatus.Declined,
                    _ => ParticipationStatus.NeedsAction,
                },
            })
            .ToList();
        return new CalendarEvent
        {
            CalendarId = default,
            Uid = uid,
            Title = (string?)item["subject"] ?? string.Empty,
            Location = (string?)item["location"]?["displayName"] ?? string.Empty,
            Description = DescriptionOf(item),
            Start = from,
            End = to,
            IsAllDay = allDay,
            TimeZone = zone,
            RecurrenceRule = item["recurrence"] is JsonObject recurrence ? Rule(recurrence, from, zone) : null,
            Reminders = reminders,
            Status = (bool?)item["isCancelled"] == true ? EventStatus.Cancelled : (string?)item["showAs"] == "tentative" ? EventStatus.Tentative : EventStatus.Confirmed,
            Organizer = attendees.Count > 0 ? organizer : null,
            Attendees = attendees,
            UpdatedAt = DateTimeOffset.TryParse((string?)item["lastModifiedDateTime"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var modified) ? modified : DateTimeOffset.UtcNow,
        };
    }

    /// <summary>
    /// An event of Shirmail as Graph JSON (times in UTC; whole days as dates; the series' rule as a Graph pattern).
    /// Without <paramref name="withBody"/>, the description is left as it is on Graph.
    /// </summary>
    internal static JsonObject ToGraph(CalendarEvent item, bool withBody = true)
    {
        var json = new JsonObject
        {
            ["subject"] = item.Title,
            ["location"] = new JsonObject { ["displayName"] = item.Location },
            ["isAllDay"] = item.IsAllDay,
            ["start"] = Time(item.Start, item.IsAllDay),
            ["end"] = Time(item.End, item.IsAllDay),
            ["isReminderOn"] = item.Reminders.Count > 0,
            ["reminderMinutesBeforeStart"] = item.Reminders.Count > 0 ? (int)item.Reminders.Min().TotalMinutes : 0,
            ["showAs"] = item.Status == EventStatus.Tentative ? "tentative" : "busy",
            ["attendees"] = new JsonArray([.. item.Attendees.Where(a => item.Organizer is null || !a.Is(item.Organizer.Email)).Select(a => (JsonNode)new JsonObject
            {
                ["emailAddress"] = new JsonObject { ["address"] = a.Email, ["name"] = a.Name },
                ["type"] = a.Role == AttendeeRole.Optional ? "optional" : "required",
            })]),
        };
        if (withBody)
        {
            json["body"] = new JsonObject { ["contentType"] = "text", ["content"] = item.Description };
        }

        if (item.RecurrenceRule is { } rule && Pattern(rule, item) is { } recurrence)
        {
            json["recurrence"] = recurrence;
        }

        return json;
    }

    /// <summary>An iCalendar rule from a Graph recurrence (the common patterns; anything else: no repetition).</summary>
    internal static string? Rule(JsonObject recurrence, DateTimeOffset start, string zone)
    {
        if (recurrence["pattern"] is not JsonObject pattern || recurrence["range"] is not JsonObject range)
        {
            return null;
        }

        var interval = Math.Max(1, (int?)pattern["interval"] ?? 1);
        var days = (pattern["daysOfWeek"] as JsonArray ?? []).Select(d => Array.IndexOf(Days, ((string?)d ?? string.Empty).ToLowerInvariant())).Where(i => i >= 0).Select(i => IcalDays[i]).ToList();
        var index = Array.IndexOf(Indexes, (string?)pattern["index"] ?? "first");
        var position = index == 4 ? "-1" : (index + 1).ToString(CultureInfo.InvariantCulture);
        var rule = ((string?)pattern["type"]) switch
        {
            "daily" => "FREQ=DAILY",
            "weekly" => days.Count > 0 ? $"FREQ=WEEKLY;BYDAY={string.Join(',', days)}" : "FREQ=WEEKLY",
            "absoluteMonthly" => $"FREQ=MONTHLY;BYMONTHDAY={(int?)pattern["dayOfMonth"] ?? start.Day}",
            "relativeMonthly" when days.Count > 0 => $"FREQ=MONTHLY;BYDAY={string.Join(',', days.Select(d => position + d))}",
            "absoluteYearly" => $"FREQ=YEARLY;BYMONTH={(int?)pattern["month"] ?? start.Month};BYMONTHDAY={(int?)pattern["dayOfMonth"] ?? start.Day}",
            "relativeYearly" when days.Count > 0 => $"FREQ=YEARLY;BYMONTH={(int?)pattern["month"] ?? start.Month};BYDAY={string.Join(',', days.Select(d => position + d))}",
            _ => null,
        };
        if (rule is null)
        {
            return null;
        }

        if (interval > 1)
        {
            rule += $";INTERVAL={interval}";
        }

        switch ((string?)range["type"])
        {
            case "numbered" when (int?)range["numberOfOccurrences"] is int count and > 0:
                rule += $";COUNT={count}";
                break;
            case "endDate" when DateOnly.TryParse((string?)range["endDate"], CultureInfo.InvariantCulture, out var last):
                var zoneInfo = TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var z) ? z : TimeZoneInfo.Utc;
                var endOfDay = last.ToDateTime(new TimeOnly(23, 59, 59));
                rule += $";UNTIL={new DateTimeOffset(endOfDay, zoneInfo.GetUtcOffset(endOfDay)).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}";
                break;
        }

        return rule;
    }

    /// <summary>
    /// A Graph recurrence from an iCalendar rule (FREQ, INTERVAL, BYDAY, BYMONTHDAY, BYMONTH, COUNT, UNTIL). A rule
    /// Graph cannot hold (an unknown day, a position other than 1 to 4 or -1) gives null.
    /// </summary>
    internal static JsonObject? Pattern(string rule, CalendarEvent item)
    {
        var parts = rule.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0].ToUpperInvariant(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First()[1].ToUpperInvariant(), StringComparer.Ordinal);
        var local = item.IsAllDay ? item.Start : TimeZoneInfo.ConvertTime(item.Start, TimeZoneInfo.TryFindSystemTimeZoneById(item.TimeZone, out var z) ? z : TimeZoneInfo.Utc);
        var interval = parts.TryGetValue("INTERVAL", out var i) && int.TryParse(i, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 1;
        var byDay = parts.TryGetValue("BYDAY", out var d) ? d.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        if (byDay.Any(x => x.Length < 2 || Array.IndexOf(IcalDays, x[^2..]) < 0))
        {
            return null;
        }

        var plainDays = byDay.Where(x => x.Length == 2).Select(x => Days[Array.IndexOf(IcalDays, x)]).ToList();
        var pattern = new JsonObject { ["interval"] = interval };
        switch (parts.GetValueOrDefault("FREQ"))
        {
            case "DAILY":
                pattern["type"] = "daily";
                break;
            case "WEEKLY":
                pattern["type"] = "weekly";
                pattern["daysOfWeek"] = new JsonArray([.. (plainDays.Count > 0 ? plainDays : [Days[(int)local.DayOfWeek]]).Select(x => (JsonNode)x)]);
                pattern["firstDayOfWeek"] = "monday";
                break;
            case "MONTHLY" when byDay.Length == 1 && byDay[0].Length > 2:
                if (!int.TryParse(byDay[0][..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var position) || position is not (-1 or (>= 1 and <= 4)))
                {
                    return null;
                }

                pattern["type"] = "relativeMonthly";
                pattern["daysOfWeek"] = new JsonArray(Days[Array.IndexOf(IcalDays, byDay[0][^2..])]);
                pattern["index"] = position == -1 ? "last" : Indexes[position - 1];
                break;
            case "MONTHLY" when byDay.Length > 0:
                return null; // several positioned days: no Graph pattern
            case "MONTHLY":
                pattern["type"] = "absoluteMonthly";
                pattern["dayOfMonth"] = parts.TryGetValue("BYMONTHDAY", out var md) && int.TryParse(md, CultureInfo.InvariantCulture, out var day) ? day : local.Day;
                break;
            case "YEARLY":
                pattern["type"] = "absoluteYearly";
                pattern["month"] = parts.TryGetValue("BYMONTH", out var m) && int.TryParse(m, CultureInfo.InvariantCulture, out var month) ? month : local.Month;
                pattern["dayOfMonth"] = parts.TryGetValue("BYMONTHDAY", out var ymd) && int.TryParse(ymd, CultureInfo.InvariantCulture, out var yday) ? yday : local.Day;
                break;
            default:
                return null;
        }

        var range = new JsonObject { ["startDate"] = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
        if (parts.TryGetValue("COUNT", out var count) && int.TryParse(count, CultureInfo.InvariantCulture, out var occurrences) && occurrences > 0)
        {
            range["type"] = "numbered";
            range["numberOfOccurrences"] = occurrences;
        }
        else if (parts.TryGetValue("UNTIL", out var until) && until.Length >= 8)
        {
            range["type"] = "endDate";
            range["endDate"] = $"{until[..4]}-{until[4..6]}-{until[6..8]}";
        }
        else
        {
            range["type"] = "noEnd";
        }

        return new JsonObject { ["pattern"] = pattern, ["range"] = range };
    }

    private static JsonObject Time(DateTimeOffset instant, bool allDay) => new()
    {
        ["dateTime"] = (allDay ? instant.UtcDateTime.Date : instant.UtcDateTime).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        ["timeZone"] = "UTC",
    };

    private static DateTimeOffset? Instant(JsonObject time, bool allDay)
    {
        if (!DateTime.TryParse((string?)time["dateTime"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return null;
        }

        if (allDay)
        {
            return new DateTimeOffset(value.Date, TimeSpan.Zero);
        }

        var zone = Iana((string?)time["timeZone"]);
        var info = TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var z) ? z : TimeZoneInfo.Utc;
        var unspecified = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, info.GetUtcOffset(unspecified));
    }

    /// <summary>The IANA name of a Graph (Windows) time zone; UTC when unknown.</summary>
    private static string Iana(string? zone)
    {
        if (string.IsNullOrWhiteSpace(zone) || zone.Equals("UTC", StringComparison.OrdinalIgnoreCase) || zone.Equals("tzone://Microsoft/Utc", StringComparison.OrdinalIgnoreCase))
        {
            return "UTC";
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone, out var iana))
        {
            return iana;
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var found) && found.HasIanaId ? found.Id : "UTC";
    }

    /// <summary>
    /// The items of a list, page after page. A list longer than <see cref="MaxPages"/> is an error: taken as complete,
    /// a list cut short would make the events beyond it look deleted on the server.
    /// </summary>
    private async IAsyncEnumerable<JsonObject> PagesAsync(Uri first, MailCredentials credentials, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Uri? next = first;
        for (var page = 0; next is not null; page++)
        {
            if (page == MaxPages)
            {
                throw new CalendarServerException(CalendarServerProblem.Protocol, "too many pages");
            }

            using var response = await SendAsync(HttpMethod.Get, next, null, null, credentials, cancellationToken).ConfigureAwait(false);
            Check(response, allowNotFound: false);
            var json = await BoundedContent.ReadJsonAsync(response.Content, cancellationToken).ConfigureAwait(false);
            foreach (var item in (json?["value"] as JsonArray ?? []).OfType<JsonObject>())
            {
                yield return item;
            }

            next = (string?)json?["@odata.nextLink"] is { } link && Uri.TryCreate(link, UriKind.Absolute, out var url) && Handles(url) ? url : null;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, string? body, string? etag, MailCredentials credentials, CancellationToken cancellationToken)
    {
        if (!Handles(url) || url.Scheme != Uri.UriSchemeHttps)
        {
            throw new CalendarServerException(CalendarServerProblem.Protocol, "not Graph");
        }

        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.Secret);
        // Times in UTC: Shirmail converts them itself, with the event's own zone for the series.
        request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
        if (!string.IsNullOrEmpty(etag))
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new CalendarServerException(CalendarServerProblem.Unreachable, "graph", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CalendarServerException(CalendarServerProblem.Unreachable, "timeout", ex);
        }
    }

    private static void Check(HttpResponseMessage response, bool allowNotFound)
    {
        var status = (int)response.StatusCode;
        if (status is >= 200 and < 300 || (allowNotFound && status is 404 or 410))
        {
            return;
        }

        throw new CalendarServerException(status switch
        {
            401 or 403 => CalendarServerProblem.Unauthorized,
            412 or 409 => CalendarServerProblem.Conflict,
            404 or 410 => CalendarServerProblem.NotFound,
            429 or >= 500 => CalendarServerProblem.Unreachable,
            _ => CalendarServerProblem.Protocol,
        }, status.ToString(CultureInfo.InvariantCulture));
    }
}

/// <summary>The calendar server of each account: Microsoft Graph for Microsoft accounts, CalDAV for every other one.</summary>
public sealed class CalendarServerRouter : ICalendarServer
{
    private readonly CalDavServer _caldav;
    private readonly GraphCalendarServer _graph;

    public CalendarServerRouter(CalDavServer caldav, GraphCalendarServer graph)
    {
        _caldav = caldav;
        _graph = graph;
    }

    public Task<Uri?> DiscoverAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.OAuthProvider == OAuthProvider.Microsoft
            ? _graph.DiscoverAsync(account, credentials, cancellationToken)
            : _caldav.DiscoverAsync(account, credentials, cancellationToken);
    }

    public Task<IReadOnlyList<RemoteCalendar>> ListCalendarsAsync(Uri home, MailCredentials credentials, CancellationToken cancellationToken) =>
        For(home).ListCalendarsAsync(home, credentials, cancellationToken);

    public Task<IReadOnlyList<RemoteObject>> ListObjectsAsync(Uri calendar, MailCredentials credentials, CancellationToken cancellationToken) =>
        For(calendar).ListObjectsAsync(calendar, credentials, cancellationToken);

    public Task<IReadOnlyList<RemoteObject>> GetObjectsAsync(Uri calendar, IReadOnlyList<Uri> hrefs, MailCredentials credentials, CancellationToken cancellationToken) =>
        For(calendar).GetObjectsAsync(calendar, hrefs, credentials, cancellationToken);

    public Task<RemoteWrite> PutAsync(Uri href, string data, string? etag, MailCredentials credentials, CancellationToken cancellationToken) =>
        For(href).PutAsync(href, data, etag, credentials, cancellationToken);

    public Task DeleteAsync(Uri href, string? etag, MailCredentials credentials, CancellationToken cancellationToken) =>
        For(href).DeleteAsync(href, etag, credentials, cancellationToken);

    private ICalendarServer For(Uri url) => GraphCalendarServer.Handles(url) ? _graph : _caldav;
}

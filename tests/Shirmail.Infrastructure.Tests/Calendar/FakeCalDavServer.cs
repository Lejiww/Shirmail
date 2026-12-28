// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Net;
using System.Text;
using System.Xml.Linq;

namespace Shirmail.Infrastructure.Tests.Calendar;

/// <summary>
/// A small CalDAV server in memory, as the providers answer: /.well-known redirect, principal, calendar home,
/// calendars with their tag and privileges, calendar-query, calendar-multiget, PUT and DELETE with ETags.
/// </summary>
internal sealed class FakeCalDavServer : HttpMessageHandler
{
    private static readonly XNamespace D = "DAV:";
    private static readonly XNamespace C = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace CS = "http://calendarserver.org/ns/";

    private int _etags;

    public FakeCalDavServer(string host, string user, string password)
    {
        Host = host;
        User = user;
        Password = password;
    }

    public string Host { get; }

    public string User { get; }

    public string Password { get; set; }

    /// <summary>Nothing answers any more, whatever the host.</summary>
    public bool IsDown { get; set; }

    /// <summary>Calendars by path: name, tag, read-only, objects (href path → ETag and text).</summary>
    public Dictionary<string, FakeCalendar> Calendars { get; } = new(StringComparer.Ordinal);

    public List<string> Requests { get; } = [];

    /// <summary>Hosts that received a login (it must never leave the provider's site).</summary>
    public HashSet<string> LoginsSentTo { get; } = [];

    public FakeCalendar AddCalendar(string name, bool readOnly = false)
    {
        var calendar = new FakeCalendar(name, readOnly);
        Calendars[$"/dav/calendars/ada/{name.ToLowerInvariant().Replace(' ', '-')}/"] = calendar;
        return calendar;
    }

    public string NextETag() => $"\"e{Interlocked.Increment(ref _etags)}\"";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!;
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add($"{request.Method} {url.AbsolutePath}");
        if (request.Headers.Authorization is not null)
        {
            LoginsSentTo.Add(url.Host);
        }

        if (IsDown)
        {
            throw new HttpRequestException("No route to host");
        }

        if (url.Host != Host)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var path = url.AbsolutePath;
        if (path == "/.well-known/caldav")
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
            redirect.Headers.Location = new Uri("/dav/", UriKind.Relative);
            return redirect;
        }

        var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Password}"));
        if (request.Headers.Authorization is not { Scheme: "Basic" } auth || auth.Parameter != expected)
        {
            var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            challenge.Headers.WwwAuthenticate.Add(new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "realm=\"calendar\""));
            return challenge;
        }

        return request.Method.Method switch
        {
            "PROPFIND" when path == "/dav/" => Multistatus(Response("/dav/", new XElement(D + "current-user-principal", new XElement(D + "href", "/dav/principals/ada/")))),
            "PROPFIND" when path == "/dav/principals/ada/" => Multistatus(Response(path, new XElement(C + "calendar-home-set", new XElement(D + "href", "/dav/calendars/ada/")))),
            "PROPFIND" when path == "/dav/calendars/ada/" => Multistatus([
                Response(path, new XElement(D + "resourcetype", new XElement(D + "collection"))),
                .. Calendars.Select(c => Response(c.Key,
                    new XElement(D + "resourcetype", new XElement(D + "collection"), new XElement(C + "calendar")),
                    new XElement(D + "displayname", c.Value.Name),
                    new XElement(CS + "getctag", c.Value.Tag.ToString(CultureInfo.InvariantCulture)),
                    new XElement(D + "current-user-privilege-set", c.Value.ReadOnly
                        ? new XElement(D + "privilege", new XElement(D + "read"))
                        : new XElement(D + "privilege", new XElement(D + "all"))),
                    new XElement(C + "supported-calendar-component-set", new XElement(C + "comp", new XAttribute("name", "VEVENT")))))]),
            "REPORT" when Calendars.TryGetValue(path, out var calendar) => Report(path, calendar, body),
            "PUT" => Put(path, request),
            "DELETE" => Delete(path, request),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private static HttpResponseMessage Report(string path, FakeCalendar calendar, string body)
    {
        var xml = XDocument.Parse(body);
        if (xml.Root!.Name == C + "calendar-multiget")
        {
            return Multistatus([.. xml.Root.Elements(D + "href").Select(h => h.Value)
                .Where(calendar.Objects.ContainsKey)
                .Select(h => Response(h, new XElement(D + "getetag", calendar.Objects[h].ETag), new XElement(C + "calendar-data", calendar.Objects[h].Data)))]);
        }

        return Multistatus([Response(path, new XElement(D + "resourcetype")), .. calendar.Objects.Select(o => Response(o.Key, new XElement(D + "getetag", o.Value.ETag)))]);
    }

    private HttpResponseMessage Put(string path, HttpRequestMessage request)
    {
        var (calendarPath, calendar) = Calendars.First(c => path.StartsWith(c.Key, StringComparison.Ordinal));
        _ = calendarPath;
        if (calendar.ReadOnly)
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        var exists = calendar.Objects.TryGetValue(path, out var current);
        if (request.Headers.IfNoneMatch.Count > 0 && exists)
        {
            return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
        }

        if (request.Headers.TryGetValues("If-Match", out var match) && (!exists || match.First() != current.ETag))
        {
            return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
        }

        var etag = NextETag();
        calendar.Objects[path] = (etag, request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        calendar.Tag++;
        var response = new HttpResponseMessage(exists ? HttpStatusCode.NoContent : HttpStatusCode.Created);
        response.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(etag);
        return response;
    }

    private HttpResponseMessage Delete(string path, HttpRequestMessage request)
    {
        var calendar = Calendars.First(c => path.StartsWith(c.Key, StringComparison.Ordinal)).Value;
        if (!calendar.Objects.TryGetValue(path, out var current))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (request.Headers.TryGetValues("If-Match", out var match) && match.First() != current.ETag)
        {
            return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
        }

        calendar.Objects.Remove(path);
        calendar.Tag++;
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private static XElement Response(string href, params XElement[] properties) =>
        new(D + "response", new XElement(D + "href", href),
            new XElement(D + "propstat", new XElement(D + "prop", properties), new XElement(D + "status", "HTTP/1.1 200 OK")));

    private static HttpResponseMessage Multistatus(params XElement[] responses) =>
        new((HttpStatusCode)207)
        {
            Content = new StringContent(new XDocument(new XElement(D + "multistatus", new XAttribute(XNamespace.Xmlns + "d", D), new XAttribute(XNamespace.Xmlns + "c", C),
                new XAttribute(XNamespace.Xmlns + "cs", CS), responses)).ToString(), Encoding.UTF8, "application/xml"),
        };
}

internal sealed class FakeCalendar(string name, bool readOnly)
{
    public string Name { get; set; } = name;

    public bool ReadOnly { get; } = readOnly;

    public int Tag { get; set; } = 1;

    public Dictionary<string, (string ETag, string Data)> Objects { get; } = new(StringComparer.Ordinal);
}

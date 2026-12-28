// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using DnsClient;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Calendar;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Calendar;

/// <summary>
/// CalDAV (RFC 4791) over HTTPS, with discovery by RFC 6764. Only HTTPS, certificates checked by
/// the system; redirects followed by hand, HTTPS only. The login is sent only to the exact host that asked for it
/// (HTTP 401), and only when that host belongs to the domain of the request: the account's mail domain during
/// discovery, the provider's domain for a known provider, the host of the calendar otherwise. A web site that is
/// not a calendar server never gets it, even when it asks for a login at every address
/// (<see cref="TellsCalendarApartAsync"/>). Untrusted answers: XML read without DTD, sizes bounded.
/// </summary>
public sealed partial class CalDavServer : ICalendarServer
{
    /// <summary>Largest answer read (a multiget of 50 events is far below).</summary>
    public const int MaxResponseBytes = BoundedContent.MaxBytes;

    private const int MaxRedirects = 5;

    /// <summary>An address no server has, next to the one of the calendars.</summary>
    internal const string MadeUpPath = "/.well-known/no-such-service";

    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace CalDav = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace CalendarServer = "http://calendarserver.org/ns/";
    private static readonly XNamespace Apple = "http://apple.com/ns/ical/";

    /// <summary>Calendar servers of providers whose domain does not announce them (RFC 6764 records missing).</summary>
    private static readonly (string[] Domains, string Url)[] KnownProviders =
    [
        (["icloud.com", "me.com", "mac.com"], "https://caldav.icloud.com/"),
        (["fastmail.com", "fastmail.fm", "messagingengine.com"], "https://caldav.fastmail.com/"),
        (["yahoo.com", "yahoo.fr", "yahoo.co.uk", "ymail.com", "rocketmail.com"], "https://caldav.calendar.yahoo.com/"),
        (["zoho.com", "zohomail.com", "zohomail.eu", "zoho.eu"], "https://calendar.zoho.com/"),
        (["mailbox.org"], "https://dav.mailbox.org/"),
        (["posteo.de", "posteo.net"], "https://posteo.de:8443/"),
        (["ik.me", "infomaniak.com", "ikmail.com"], "https://sync.infomaniak.com/"),
        (["gmx.com", "gmx.net", "gmx.de", "gmx.fr", "web.de"], "https://caldav.gmx.net/"),
    ];

    private const string GoogleHost = "apidata.googleusercontent.com";

    /// <summary>The domains of the known providers' servers (their redirects stay within them).</summary>
    private static readonly string[] ProviderDomains =
        [.. KnownProviders.Select(p => new Uri(p.Url).Host).Append(GoogleHost).Select(h => string.Join('.', h.Split('.')[^2..])).Distinct(StringComparer.OrdinalIgnoreCase)];

    private readonly HttpClient _http;
    private readonly Func<ILookupClient?>? _dns;

    /// <summary>Hosts (with their port) that asked for the login: it is sent to them at once from then on, never to the others.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _challenged = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<CalDavServer> _logger;

    /// <param name="http">A client that does not follow redirects by itself (they are followed here).</param>
    /// <param name="dns">The resolver of the network in use (none: no SRV lookup).</param>
    public CalDavServer(HttpClient http, Func<ILookupClient?>? dns, ILogger<CalDavServer> logger)
    {
        _http = http;
        _dns = dns;
        _logger = logger;
    }

    /// <summary>The handler to build <see cref="HttpClient"/> with: no automatic redirect, no cookie.</summary>
    public static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        // Closed while the radio of a phone is still on: a minute later, closing it would wake the radio up again.
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(5),
    };

    public async Task<Uri?> DiscoverAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        bool refused = false, answered = false, unsure = false;
        var domain = MailDomainOf(account);
        foreach (var (start, announced) in await CandidatesAsync(account, cancellationToken).ConfigureAwait(false))
        {
            Uri? principal = null;
            try
            {
                var scope = ScopeOf(start, domain);
                if (!announced && !await TellsCalendarApartAsync(start, scope, cancellationToken).ConfigureAwait(false))
                {
                    answered = true;
                    LogProtectedSite(start.Host);
                    continue;
                }

                principal = await PrincipalAsync(start, scope, credentials, cancellationToken).ConfigureAwait(false);
                answered = true;
                if (principal is null)
                {
                    continue;
                }

                var home = await HomeAsync(principal, scope, credentials, cancellationToken).ConfigureAwait(false);
                if (home is not null)
                {
                    return home;
                }
            }
            catch (CalendarServerException ex) when (ex.Problem == CalendarServerProblem.Unauthorized)
            {
                refused = true;
                LogRefused(start.Host, ex.Message);
            }
            catch (CalendarServerException ex) when (ex.Problem is CalendarServerProblem.NotFound or CalendarServerProblem.Protocol or CalendarServerProblem.Unreachable)
            {
                answered |= ex.Problem != CalendarServerProblem.Unreachable;
                unsure |= ex.Problem == CalendarServerProblem.Unreachable && principal is not null;
                LogNothingAt(start.Host, ex.Problem);
            }
        }

        // A server that refused the login has calendars: say it, rather than "no calendar".
        if (refused)
        {
            throw new CalendarServerException(CalendarServerProblem.Unauthorized);
        }

        // Nobody answered (no network, a server down): that is not "no calendar" either.
        return answered && !unsure ? null : throw new CalendarServerException(CalendarServerProblem.Unreachable, "discovery");
    }

    /// <summary>
    /// Whether the host of a guessed address knows calendars, asked without the login. A web site protected as a whole
    /// asks for a login at any address, so its question says nothing of calendars. A calendar server treats its own
    /// address differently from a made-up one (it leads to its service, or only that one exists), or names itself.
    /// </summary>
    private async Task<bool> TellsCalendarApartAsync(Uri start, string scope, CancellationToken cancellationToken)
    {
        var asked = await AskWithoutLoginAsync(start, scope, cancellationToken).ConfigureAwait(false);
        return !asked.LoginWanted || asked.NamesCalendars
            || asked != await AskWithoutLoginAsync(new Uri(start, MadeUpPath), scope, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What a host answers to somebody without a login, and where its redirects led (no path: the address asked for).</summary>
    private async Task<(bool LoginWanted, bool NamesCalendars, string Host, string? Path)> AskWithoutLoginAsync(Uri url, string scope, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpMethod("PROPFIND"), url, scope, () => XmlContent(PrincipalQuery()), request => request.Headers.TryAddWithoutValidation("Depth", "0"), null, cancellationToken).ConfigureAwait(false);
        var end = response.RequestMessage?.RequestUri ?? url;
        return (response.StatusCode == HttpStatusCode.Unauthorized,
            response.Headers.TryGetValues("DAV", out var features) && features.Any(f => f.Contains("calendar-access", StringComparison.OrdinalIgnoreCase)),
            end.Authority,
            end.AbsolutePath == url.AbsolutePath ? null : end.AbsolutePath);
    }

    public async Task<IReadOnlyList<RemoteCalendar>> ListCalendarsAsync(Uri home, MailCredentials credentials, CancellationToken cancellationToken)
    {
        var body = new XDocument(new XElement(Dav + "propfind", new XAttribute(XNamespace.Xmlns + "d", Dav), new XAttribute(XNamespace.Xmlns + "c", CalDav),
            new XAttribute(XNamespace.Xmlns + "cs", CalendarServer), new XAttribute(XNamespace.Xmlns + "a", Apple),
            new XElement(Dav + "prop",
                new XElement(Dav + "resourcetype"), new XElement(Dav + "displayname"), new XElement(CalendarServer + "getctag"), new XElement(Dav + "sync-token"),
                new XElement(Dav + "current-user-privilege-set"), new XElement(CalDav + "supported-calendar-component-set"), new XElement(Apple + "calendar-color"))));
        var (url, xml) = await SendXmlAsync("PROPFIND", home, ScopeOf(home, null), body, "1", credentials, cancellationToken).ConfigureAwait(false);
        var result = new List<RemoteCalendar>();
        foreach (var response in Responses(xml))
        {
            var prop = OkProp(response);
            if (prop?.Element(Dav + "resourcetype")?.Element(CalDav + "calendar") is null)
            {
                continue;
            }

            var components = prop.Element(CalDav + "supported-calendar-component-set")?.Elements(CalDav + "comp").Select(c => (string?)c.Attribute("name")).ToList();
            if (components is { Count: > 0 } && !components.Contains("VEVENT", StringComparer.OrdinalIgnoreCase))
            {
                continue; // tasks only
            }

            var privileges = prop.Element(Dav + "current-user-privilege-set")?.Descendants(Dav + "privilege").SelectMany(p => p.Elements()).Select(e => e.Name.LocalName).ToHashSet();
            var readOnly = privileges is { Count: > 0 } && !privileges.Overlaps(["write", "write-content", "all", "bind"]);
            var href = Href(url, response);
            var name = (string?)prop.Element(Dav + "displayname");
            result.Add(new RemoteCalendar(href, string.IsNullOrWhiteSpace(name) ? Uri.UnescapeDataString(href.Segments[^1].Trim('/')) : name.Trim(), readOnly)
            {
                Tag = (string?)prop.Element(CalendarServer + "getctag") ?? (string?)prop.Element(Dav + "sync-token"),
                Color = (string?)prop.Element(Apple + "calendar-color"),
            });
        }

        return result;
    }

    public async Task<IReadOnlyList<RemoteObject>> ListObjectsAsync(Uri calendar, MailCredentials credentials, CancellationToken cancellationToken)
    {
        var body = new XDocument(new XElement(CalDav + "calendar-query", new XAttribute(XNamespace.Xmlns + "d", Dav), new XAttribute(XNamespace.Xmlns + "c", CalDav),
            new XElement(Dav + "prop", new XElement(Dav + "getetag")),
            new XElement(CalDav + "filter", new XElement(CalDav + "comp-filter", new XAttribute("name", "VCALENDAR"),
                new XElement(CalDav + "comp-filter", new XAttribute("name", "VEVENT"))))));
        var (url, xml) = await SendXmlAsync("REPORT", calendar, ScopeOf(calendar, null), body, "1", credentials, cancellationToken).ConfigureAwait(false);
        return [.. Responses(xml)
            .Select(r => (Response: r, Prop: OkProp(r)))
            .Where(r => r.Prop?.Element(Dav + "getetag") is not null)
            .Select(r => new RemoteObject(Href(url, r.Response), (string)r.Prop!.Element(Dav + "getetag")!))
            .Where(o => !Same(o.Href, calendar))];
    }

    public async Task<IReadOnlyList<RemoteObject>> GetObjectsAsync(Uri calendar, IReadOnlyList<Uri> hrefs, MailCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hrefs);
        if (hrefs.Count == 0)
        {
            return [];
        }

        var body = new XDocument(new XElement(CalDav + "calendar-multiget", new XAttribute(XNamespace.Xmlns + "d", Dav), new XAttribute(XNamespace.Xmlns + "c", CalDav),
            new XElement(Dav + "prop", new XElement(Dav + "getetag"), new XElement(CalDav + "calendar-data")),
            hrefs.Select(h => new XElement(Dav + "href", h.AbsolutePath))));
        var (url, xml) = await SendXmlAsync("REPORT", calendar, ScopeOf(calendar, null), body, "1", credentials, cancellationToken).ConfigureAwait(false);
        return [.. Responses(xml)
            .Select(r => (Response: r, Prop: OkProp(r)))
            .Where(r => r.Prop?.Element(CalDav + "calendar-data") is not null)
            .Select(r => new RemoteObject(Href(url, r.Response), (string?)r.Prop!.Element(Dav + "getetag") ?? string.Empty, (string)r.Prop.Element(CalDav + "calendar-data")!))];
    }

    public async Task<RemoteWrite> PutAsync(Uri href, string data, string? etag, MailCredentials credentials, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Put, href, ScopeOf(href, null), () =>
        {
            var content = new StringContent(data, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/calendar") { CharSet = "utf-8" };
            return content;
        }, request =>
        {
            if (string.IsNullOrEmpty(etag))
            {
                request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
            }
            else
            {
                request.Headers.TryAddWithoutValidation("If-Match", etag);
            }
        }, credentials, cancellationToken).ConfigureAwait(false);
        Check(response, allowNotFound: false);
        return new RemoteWrite(response.Headers.ETag?.ToString());
    }

    public async Task DeleteAsync(Uri href, string? etag, MailCredentials credentials, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, href, ScopeOf(href, null), null, request =>
        {
            if (!string.IsNullOrEmpty(etag))
            {
                request.Headers.TryAddWithoutValidation("If-Match", etag);
            }
        }, credentials, cancellationToken).ConfigureAwait(false);
        Check(response, allowNotFound: true);
    }

    /// <summary>
    /// Where to look, in order: a known provider, RFC 6764 SRV, the domain's and the mail server's /.well-known/caldav.
    /// The first two are announced as calendar servers; the last ones are guesses.
    /// </summary>
    private async Task<IReadOnlyList<(Uri Start, bool Announced)>> CandidatesAsync(Account account, CancellationToken cancellationToken)
    {
        var domain = MailDomainOf(account);
        var result = new List<Uri>();
        if (account.OAuthProvider == OAuthProvider.Google)
        {
            // Google (Gmail and Workspace domains): its CalDAV endpoint, with the OAuth token.
            result.Add(new Uri($"https://{GoogleHost}/caldav/v2/{Uri.EscapeDataString(account.EmailAddress.Trim())}/user"));
        }

        foreach (var (domains, url) in KnownProviders)
        {
            if (domains.Contains(domain, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(new Uri(url));
            }
        }

        if (_dns?.Invoke() is { } dns)
        {
            try
            {
                var answer = await dns.QueryAsync($"_caldavs._tcp.{domain}", QueryType.SRV, cancellationToken: cancellationToken).ConfigureAwait(false);
                foreach (var record in answer.Answers.SrvRecords().OrderBy(r => r.Priority).ThenByDescending(r => r.Weight))
                {
                    var target = record.Target.Value.TrimEnd('.');
                    if (target.Length > 0 && target != "." && MailDomains.IsWithin(target, domain))
                    {
                        result.Add(new UriBuilder(Uri.UriSchemeHttps, target, record.Port, "/.well-known/caldav").Uri);
                    }
                }
            }
            catch (DnsResponseException)
            {
                // No record: the other ways are tried.
            }
        }

        var announced = result.Count;
        result.Add(new Uri($"https://{domain}/.well-known/caldav"));
        var mailHost = account.Incoming.Host.Trim().ToLowerInvariant();
        if (MailDomains.IsWithin(mailHost, domain) && mailHost != domain)
        {
            result.Add(new Uri($"https://{mailHost}/.well-known/caldav"));
        }

        return [.. result.Select((url, i) => (Start: url, Announced: i < announced)).DistinctBy(c => c.Start.AbsoluteUri)];
    }

    private static XDocument PrincipalQuery() => new(new XElement(Dav + "propfind", new XAttribute(XNamespace.Xmlns + "d", Dav),
        new XElement(Dav + "prop", new XElement(Dav + "current-user-principal"), new XElement(CalDav + "calendar-home-set"))));

    private static StringContent XmlContent(XDocument body)
    {
        var content = new StringContent(body.ToString(SaveOptions.DisableFormatting), Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        return content;
    }

    private async Task<Uri?> PrincipalAsync(Uri start, string scope, MailCredentials credentials, CancellationToken cancellationToken)
    {
        var (url, xml) = await SendXmlAsync("PROPFIND", start, scope, PrincipalQuery(), "0", credentials, cancellationToken).ConfigureAwait(false);
        var prop = Responses(xml).Select(OkProp).FirstOrDefault(p => p is not null);
        if (prop?.Element(CalDav + "calendar-home-set")?.Element(Dav + "href") is { } home)
        {
            return new Uri(url, home.Value.Trim()); // some servers answer the home at once; it is checked as a principal below
        }

        return prop?.Element(Dav + "current-user-principal")?.Element(Dav + "href") is { } principal ? new Uri(url, principal.Value.Trim()) : null;
    }

    private async Task<Uri?> HomeAsync(Uri principal, string scope, MailCredentials credentials, CancellationToken cancellationToken)
    {
        var body = new XDocument(new XElement(Dav + "propfind", new XAttribute(XNamespace.Xmlns + "d", Dav), new XAttribute(XNamespace.Xmlns + "c", CalDav),
            new XElement(Dav + "prop", new XElement(CalDav + "calendar-home-set"), new XElement(Dav + "resourcetype"))));
        var (url, xml) = await SendXmlAsync("PROPFIND", principal, scope, body, "0", credentials, cancellationToken).ConfigureAwait(false);
        var prop = Responses(xml).Select(OkProp).FirstOrDefault(p => p is not null);
        if (prop?.Element(CalDav + "calendar-home-set")?.Element(Dav + "href") is { } home)
        {
            return new Uri(url, home.Value.Trim());
        }

        // Answered by a calendar home itself (it holds calendars): that is the home.
        return prop?.Element(Dav + "resourcetype")?.Element(Dav + "collection") is not null ? url : null;
    }

    private async Task<(Uri Url, XDocument Xml)> SendXmlAsync(string method, Uri url, string scope, XDocument body, string depth, MailCredentials credentials, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(new HttpMethod(method), url, scope, () => XmlContent(body), request => request.Headers.TryAddWithoutValidation("Depth", depth), credentials, cancellationToken).ConfigureAwait(false);
        Check(response, allowNotFound: false);
        var final = response.RequestMessage?.RequestUri ?? url;
        var text = await BoundedContent.ReadTextAsync(response.Content, cancellationToken).ConfigureAwait(false);
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return (final, XDocument.Load(reader));
        }
        catch (XmlException ex)
        {
            throw new CalendarServerException(CalendarServerProblem.Protocol, "not XML", ex);
        }
    }

    /// <summary>
    /// One request, following up to five HTTPS redirects. The login goes only to a host within
    /// <paramref name="scope"/>, and only once that very host asked for it (or a known provider's own host).
    /// Without <paramref name="credentials"/>, the question about the login is the answer.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, string scope, Func<HttpContent>? content, Action<HttpRequestMessage> prepare, MailCredentials? credentials, CancellationToken cancellationToken)
    {
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            throw new CalendarServerException(CalendarServerProblem.Protocol, "not HTTPS");
        }

        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(method, url) { Content = content?.Invoke() };
            prepare(request);
            var allowed = credentials is not null && LoginAllowed(url.Host, scope);
            var withLogin = allowed && (_challenged.ContainsKey(url.Authority) || IsProviderHost(url.Host));
            if (withLogin)
            {
                request.Headers.Authorization = credentials!.Kind == CredentialKind.AccessToken
                    ? new AuthenticationHeaderValue("Bearer", credentials.Secret)
                    : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.UserName}:{credentials.Secret}")));
            }

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new CalendarServerException(CalendarServerProblem.Unreachable, url.Host, ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new CalendarServerException(CalendarServerProblem.Unreachable, "timeout", ex);
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized && !withLogin && allowed && response.Headers.WwwAuthenticate.Count > 0 && hop < MaxRedirects)
            {
                // 401 challenge: retry the same request with credentials.
                response.Dispose();
                _challenged[url.Authority] = true;
                continue;
            }

            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location && hop < MaxRedirects)
            {
                var next = location.IsAbsoluteUri ? location : new Uri(url, location);
                response.Dispose();
                if (next.Scheme != Uri.UriSchemeHttps)
                {
                    throw new CalendarServerException(CalendarServerProblem.Protocol, "redirected away from HTTPS");
                }

                url = next;
                continue;
            }

            response.RequestMessage ??= request; // the last address, and whether it got the login
            return response;
        }
    }

    private static void Check(HttpResponseMessage response, bool allowNotFound)
    {
        var status = (int)response.StatusCode;
        if (status is >= 200 and < 300 || (allowNotFound && status is 404 or 410))
        {
            return;
        }

        // Refused without having been given a login: the server wants nobody here, the login is not in question.
        var withLogin = response.RequestMessage?.Headers.Authorization is not null;
        throw new CalendarServerException(status switch
        {
            401 or 403 when withLogin => CalendarServerProblem.Unauthorized,
            412 => CalendarServerProblem.Conflict,
            404 or 410 => CalendarServerProblem.NotFound,
            >= 500 => CalendarServerProblem.Unreachable,
            _ => CalendarServerProblem.Protocol,
        }, status.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static IEnumerable<XElement> Responses(XDocument xml) => xml.Root?.Elements(Dav + "response") ?? [];

    /// <summary>The properties of a response found with status 200.</summary>
    private static XElement? OkProp(XElement response) => response.Elements(Dav + "propstat")
        .FirstOrDefault(p => ((string?)p.Element(Dav + "status") ?? string.Empty).Contains(" 200", StringComparison.Ordinal))?.Element(Dav + "prop");

    private static Uri Href(Uri baseUrl, XElement response) => new(baseUrl, ((string?)response.Element(Dav + "href") ?? string.Empty).Trim());

    private static bool Same(Uri a, Uri b) => string.Equals(a.AbsolutePath.TrimEnd('/'), b.AbsolutePath.TrimEnd('/'), StringComparison.Ordinal);

    /// <summary>A calendar server of a known provider: the login goes at once (the provider's own host).</summary>
    private static bool IsProviderHost(string host) =>
        host.Equals(GoogleHost, StringComparison.OrdinalIgnoreCase)
        || KnownProviders.Any(p => new Uri(p.Url).Host.Equals(host, StringComparison.OrdinalIgnoreCase));

    private static string MailDomainOf(Account account) =>
        account.EmailAddress[(account.EmailAddress.LastIndexOf('@') + 1)..].Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>
    /// The domain whose hosts may receive the login for a request to <paramref name="start"/>: the provider's domain
    /// for a known provider's server, else the account's mail domain (discovery), else the host itself.
    /// </summary>
    internal static string ScopeOf(Uri start, string? accountDomain) =>
        ProviderDomains.FirstOrDefault(d => MailDomains.IsWithin(start.Host, d))
        ?? (accountDomain is { Length: > 0 } && MailDomains.IsWithin(start.Host, accountDomain) ? accountDomain : start.Host.ToLowerInvariant());

    /// <summary>The host is the scope or one of its subdomains (never a sibling under a public suffix such as co.uk).</summary>
    internal static bool LoginAllowed(string host, string scope) => MailDomains.IsWithin(host, scope);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar server at {Host} refused the login: {Status}")]
    private partial void LogRefused(string host, string status);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Host} asks for a login at any address: a protected web site, not a calendar server; the login was not sent")]
    private partial void LogProtectedSite(string host);

    [LoggerMessage(Level = LogLevel.Debug, Message = "No calendar server at {Host}: {Problem}")]
    private partial void LogNothingAt(string host, CalendarServerProblem problem);
}

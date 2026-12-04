// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Shirmail.Domain.Mail;

/// <summary>One header field of a message: its name, its value unfolded, and its raw text as received.</summary>
public sealed record HeaderField(string Name, string Value, string Raw);

/// <summary>Authentication method reported by the receiving server (RFC 8601).</summary>
public enum AuthMethod
{
    Spf,
    Dkim,
    Dmarc,
}

/// <summary>Result of one authentication check; <see cref="Missing"/> when the server did not report it.</summary>
public enum AuthVerdict
{
    Missing,
    Pass,
    Fail,
    SoftFail,
    Neutral,
    None,
    TempError,
    PermError,
    Policy,
    Other,
}

/// <summary>A check as reported: verdict, the domain it is about (SPF: envelope sender, DKIM: d=, DMARC: From), and the server's comment.</summary>
public sealed record AuthCheck(AuthMethod Method, AuthVerdict Verdict, string? Domain, string? Comment)
{
    /// <summary>DKIM selector (s=), when given.</summary>
    public string? Selector { get; init; }

    /// <summary>True when the domain checked is the From domain or shares its organizational domain (relaxed alignment).</summary>
    public bool IsAligned { get; init; }
}

/// <summary>Overall judgement of where the message comes from.</summary>
public enum OriginVerdict
{
    /// <summary>The From domain is authenticated (DMARC pass, or an aligned SPF/DKIM pass).</summary>
    Verified,

    /// <summary>Nothing proves or disproves the From domain.</summary>
    Unverified,

    /// <summary>Authentication failed: the From address may be forged.</summary>
    Failed,
}

/// <summary>Things worth a look in the headers, as codes the presentation translates.</summary>
public enum OriginWarning
{
    NoAuthenticationResults,
    DmarcFailed,
    SpfFailed,
    DkimFailed,
    FromNotAuthenticated,
    ReplyToOtherDomain,
    ReturnPathOtherDomain,
    DisplayNameHasOtherAddress,
    UnencryptedHop,

    /// <summary>
    /// The topmost Authentication-Results was not written by a server trusted for the account
    /// (its authserv-id is neither in the domain of the account's incoming server nor a known
    /// receiving server of that provider): it may come from the sender, so it is ignored.
    /// </summary>
    UntrustedAuthenticationResults,
}

/// <summary>One server the message went through, oldest first.</summary>
public sealed record RouteHop(string? FromHost, string? FromReverseName, string? FromIp, string? ByHost, string? Protocol, DateTimeOffset? Date)
{
    /// <summary>Time spent since the previous hop (null for the first one or when the clocks disagree).</summary>
    public TimeSpan? Delay { get; init; }

    /// <summary>True when the hop says it used TLS; false when it says plain SMTP; null when it does not say.</summary>
    public bool? Encrypted { get; init; }

    /// <summary>True when <see cref="FromIp"/> is a public Internet address.</summary>
    public bool IsPublicIp { get; init; }

    /// <summary>The Received header as written by the server.</summary>
    public string Raw { get; init; } = string.Empty;
}

/// <summary>Who claims to have sent the message, and what the headers prove about it.</summary>
public sealed record OriginReport(
    OriginVerdict Verdict,
    string? AuthServer,
    AuthCheck Spf,
    IReadOnlyList<AuthCheck> Dkim,
    AuthCheck Dmarc,
    IReadOnlyList<RouteHop> Route,
    IReadOnlyList<OriginWarning> Warnings)
{
    public string? From { get; init; }

    public string? FromDomain { get; init; }

    public string? ReplyTo { get; init; }

    public string? ReturnPath { get; init; }

    public string? Sender { get; init; }

    public string? MessageId { get; init; }

    public string? Mailer { get; init; }

    /// <summary>First public address the message was received from: where it most likely entered the Internet.</summary>
    public string? OriginIp { get; init; }

    public string? OriginHost { get; init; }

    /// <summary>Time from the first to the last hop.</summary>
    public TimeSpan? TotalDelay { get; init; }
}

/// <summary>
/// Reads the origin of a message from its headers: authentication results written by the receiving
/// server (RFC 8601, Received-SPF as a fallback), DKIM signatures, the Received chain and the
/// sender identities. Only the topmost Authentication-Results header is read, and only when its
/// authserv-id belongs to the account's incoming server (or is a known receiving server of that
/// provider): any other one may have been written by the sender. Pure and offline: nothing is
/// looked up on the network.
/// </summary>
public static partial class MessageOrigin
{
    /// <summary>Longest header value read, in characters; the rest of a longer one is ignored.</summary>
    public const int MaxHeaderLength = 16 * 1024;

    /// <summary>Longest time one regular expression may run on a header.</summary>
    private const int RegexTimeoutMilliseconds = 200;

    /// <summary>
    /// Analyses <paramref name="headers"/> for an account whose incoming (IMAP) server is
    /// <paramref name="incomingHost"/>. Without it, no authentication result is trusted and the
    /// verdict is at best <see cref="OriginVerdict.Unverified"/>.
    /// </summary>
    public static OriginReport Analyse(IReadOnlyList<HeaderField> headers, string? incomingHost)
    {
        ArgumentNullException.ThrowIfNull(headers);
        headers = Bounded(headers);
        var from = First(headers, "From");
        var fromAddress = AddressOf(from);
        var fromDomain = DomainOf(fromAddress);
        var replyTo = AddressOf(First(headers, "Reply-To"));
        var returnPath = AddressOf(First(headers, "Return-Path"));

        var (claimedServer, claimedResults, present) = ReadAuthenticationResults(headers);
        var trusted = present && IsTrustedAuthServer(claimedServer, incomingHost);
        var server = trusted ? claimedServer : null;
        var results = trusted ? claimedResults : [];
        var spf = results.FirstOrDefault(c => c.Method == AuthMethod.Spf) ?? ReceivedSpf(headers) ?? Missing(AuthMethod.Spf);
        if (spf.Verdict != AuthVerdict.Missing && spf.Domain is null && returnPath is not null)
        {
            spf = spf with { Domain = DomainOf(returnPath) };
        }

        var dkim = results.Where(c => c.Method == AuthMethod.Dkim).ToList();
        if (dkim.Count == 0)
        {
            // No result for DKIM: the signatures are still listed, unchecked.
            dkim = [.. All(headers, "DKIM-Signature").Select(h => Tags(h.Value)).Select(t => new AuthCheck(AuthMethod.Dkim, AuthVerdict.Missing, t.GetValueOrDefault("d"), null) { Selector = t.GetValueOrDefault("s") })];
        }

        var dmarc = results.FirstOrDefault(c => c.Method == AuthMethod.Dmarc) ?? Missing(AuthMethod.Dmarc);
        if (dmarc.Verdict != AuthVerdict.Missing && dmarc.Domain is null)
        {
            dmarc = dmarc with { Domain = fromDomain };
        }

        spf = spf with { IsAligned = IsAligned(spf.Domain, fromDomain) };
        dkim = [.. dkim.Select(d => d with { IsAligned = IsAligned(d.Domain, fromDomain) })];
        dmarc = dmarc with { IsAligned = IsAligned(dmarc.Domain, fromDomain) };

        var route = ReadRoute(headers);
        var origin = route.FirstOrDefault(h => h.IsPublicIp);
        var originIp = origin?.FromIp ?? OriginatingIp(headers);
        var verdict = VerdictOf(spf, dkim, dmarc);
        if (!trusted && verdict == OriginVerdict.Verified)
        {
            // Received-SPF alone, or results of an unknown server: nothing vouches for them.
            verdict = OriginVerdict.Unverified;
        }

        var warnings = WarningsOf(verdict, results.Count > 0 || spf.Verdict != AuthVerdict.Missing, present && !trusted, spf, dkim, dmarc, from, fromAddress, fromDomain, replyTo, returnPath, route);
        TimeSpan? total = route.Count > 1 && route[0].Date is { } start && route[^1].Date is { } end && end >= start ? end - start : null;

        return new OriginReport(verdict, server, spf, dkim, dmarc, route, warnings)
        {
            From = from,
            FromDomain = fromDomain,
            ReplyTo = replyTo,
            ReturnPath = returnPath,
            Sender = AddressOf(First(headers, "Sender")),
            MessageId = First(headers, "Message-ID")?.Trim(),
            Mailer = (First(headers, "X-Mailer") ?? First(headers, "User-Agent"))?.Trim(),
            OriginIp = originIp,
            OriginHost = origin?.FromReverseName ?? origin?.FromHost,
            TotalDelay = total,
        };
    }

    private static AuthCheck Missing(AuthMethod method) => new(method, AuthVerdict.Missing, null, null);

    private static OriginVerdict VerdictOf(AuthCheck spf, IReadOnlyList<AuthCheck> dkim, AuthCheck dmarc)
    {
        if (dmarc.Verdict == AuthVerdict.Pass)
        {
            return OriginVerdict.Verified;
        }

        if (dmarc.Verdict is AuthVerdict.Fail)
        {
            return OriginVerdict.Failed;
        }

        var alignedPass = (spf.Verdict == AuthVerdict.Pass && spf.IsAligned) || dkim.Any(d => d.Verdict == AuthVerdict.Pass && d.IsAligned);
        if (alignedPass)
        {
            return OriginVerdict.Verified;
        }

        var spfFailed = spf.Verdict is AuthVerdict.Fail;
        var dkimFailed = dkim.Any(d => d.Verdict == AuthVerdict.Fail) && !dkim.Any(d => d.Verdict == AuthVerdict.Pass);
        return spfFailed || dkimFailed ? OriginVerdict.Failed : OriginVerdict.Unverified;
    }

    private static List<OriginWarning> WarningsOf(
        OriginVerdict verdict, bool hasResults, bool untrustedResults, AuthCheck spf, IReadOnlyList<AuthCheck> dkim, AuthCheck dmarc,
        string? from, string? fromAddress, string? fromDomain, string? replyTo, string? returnPath, IReadOnlyList<RouteHop> route)
    {
        var warnings = new List<OriginWarning>();
        if (untrustedResults)
        {
            warnings.Add(OriginWarning.UntrustedAuthenticationResults);
        }
        else if (!hasResults)
        {
            warnings.Add(OriginWarning.NoAuthenticationResults);
        }

        if (dmarc.Verdict == AuthVerdict.Fail)
        {
            warnings.Add(OriginWarning.DmarcFailed);
        }

        if (spf.Verdict is AuthVerdict.Fail or AuthVerdict.SoftFail)
        {
            warnings.Add(OriginWarning.SpfFailed);
        }

        if (dkim.Any(d => d.Verdict is AuthVerdict.Fail or AuthVerdict.PermError))
        {
            warnings.Add(OriginWarning.DkimFailed);
        }

        if (hasResults && verdict == OriginVerdict.Unverified)
        {
            warnings.Add(OriginWarning.FromNotAuthenticated);
        }

        if (replyTo is not null && fromDomain is not null && !IsAligned(DomainOf(replyTo), fromDomain))
        {
            warnings.Add(OriginWarning.ReplyToOtherDomain);
        }

        // A bounce address elsewhere is common (mailing services); worth a look only when nothing vouches for the sender.
        if (returnPath is not null && fromDomain is not null && verdict != OriginVerdict.Verified && !IsAligned(DomainOf(returnPath), fromDomain))
        {
            warnings.Add(OriginWarning.ReturnPathOtherDomain);
        }

        if (from is not null && fromAddress is not null && DisplayNameAddress(from) is { } shown
            && !shown.Equals(fromAddress, StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(OriginWarning.DisplayNameHasOtherAddress);
        }

        if (route.Any(h => h.Encrypted == false && h.IsPublicIp))
        {
            warnings.Add(OriginWarning.UnencryptedHop);
        }

        return warnings;
    }

    // ---- Authentication-Results (RFC 8601) ----

    /// <summary>
    /// The topmost Authentication-Results header, the only one the receiving server can be relied
    /// on to have written: the ones below are never merged in, whatever their authserv-id, since
    /// the sender can write any of them. <c>Present</c> is false when the message has none.
    /// </summary>
    internal static (string? Server, List<AuthCheck> Checks, bool Present) ReadAuthenticationResults(IReadOnlyList<HeaderField> headers)
    {
        if (All(headers, "Authentication-Results").FirstOrDefault() is not { } top)
        {
            return (null, [], false);
        }

        var (server, checks) = ParseResults(top.Value);
        return (server, checks, true);
    }

    // Receiving servers of the big providers, whose authserv-id is outside the domain of their
    // IMAP server (imap.gmail.com: mx.google.com; outlook.office365.com: *.outlook.com, or none).
    private static readonly string[] GoogleIncomingDomains = ["gmail.com", "googlemail.com", "google.com"];
    private static readonly string[] MicrosoftIncomingDomains = ["office365.com", "outlook.com", "hotmail.com", "live.com"];

    /// <summary>
    /// True when <paramref name="authServer"/> (null when the header has no authserv-id) can be
    /// trusted for an account whose incoming server is <paramref name="incomingHost"/>: it is in
    /// the registered domain of that server, or it is a known receiving server of its provider.
    /// </summary>
    public static bool IsTrustedAuthServer(string? authServer, string? incomingHost)
    {
        var incoming = incomingHost?.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(incoming))
        {
            return false;
        }

        var incomingOrg = OrganizationalDomain(incoming);
        var isMicrosoft = MicrosoftIncomingDomains.Contains(incomingOrg, StringComparer.Ordinal);
        var server = authServer?.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(server))
        {
            // Exchange Online writes its results without authserv-id.
            return isMicrosoft;
        }

        if (string.Equals(OrganizationalDomain(server), incomingOrg, StringComparison.Ordinal))
        {
            return true;
        }

        if (GoogleIncomingDomains.Contains(incomingOrg, StringComparer.Ordinal))
        {
            return server == "mx.google.com";
        }

        return isMicrosoft && (server == "outlook.com" || server.EndsWith(".outlook.com", StringComparison.Ordinal));
    }

    /// <summary>Header values cut to <see cref="MaxHeaderLength"/>, so that no header costs more than that to read.</summary>
    private static IReadOnlyList<HeaderField> Bounded(IReadOnlyList<HeaderField> headers) =>
        headers.All(h => h.Value.Length <= MaxHeaderLength)
            ? headers
            : [.. headers.Select(h => h.Value.Length <= MaxHeaderLength ? h : h with { Value = h.Value[..MaxHeaderLength] })];

    internal static (string? Server, List<AuthCheck> Checks) ParseResults(string value)
    {
        var segments = SplitOutsideQuotesAndComments(value, ';');
        string? server = null;
        var checks = new List<AuthCheck>();
        for (var i = 0; i < segments.Count; i++)
        {
            var (text, comments) = StripComments(segments[i]);
            var tokens = Tokens(text);
            if (tokens.Count == 0)
            {
                continue;
            }

            // The first segment is the authserv-id, unless the server left it out (Microsoft 365).
            if (i == 0 && !tokens[0].Contains('=', StringComparison.Ordinal))
            {
                server = tokens[0];
                continue;
            }

            var head = tokens[0].Split('=', 2);
            var method = head[0].Split('/')[0].Trim().ToLowerInvariant() switch
            {
                "spf" => AuthMethod.Spf,
                "dkim" => AuthMethod.Dkim,
                "dmarc" => AuthMethod.Dmarc,
                _ => (AuthMethod?)null,
            };
            if (method is null || head.Length < 2)
            {
                continue;
            }

            var properties = tokens.Skip(1).Select(t => t.Split('=', 2)).Where(p => p.Length == 2)
                .GroupBy(p => p[0].Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => Unquote(g.First()[1]));
            string? domain = method switch
            {
                AuthMethod.Spf => DomainOf(properties.GetValueOrDefault("smtp.mailfrom")) ?? properties.GetValueOrDefault("smtp.helo"),
                AuthMethod.Dkim => properties.GetValueOrDefault("header.d") ?? DomainOf(properties.GetValueOrDefault("header.i")),
                _ => properties.GetValueOrDefault("header.from"),
            };
            checks.Add(new AuthCheck(method.Value, VerdictOf(head[1]), domain?.Trim().ToLowerInvariant(), comments.FirstOrDefault())
            {
                Selector = method == AuthMethod.Dkim ? properties.GetValueOrDefault("header.s") : null,
            });
        }

        return (server, checks);
    }

    private static AuthVerdict VerdictOf(string result) => Unquote(result).Trim().ToLowerInvariant() switch
    {
        "pass" => AuthVerdict.Pass,
        "fail" or "hardfail" => AuthVerdict.Fail,
        "softfail" => AuthVerdict.SoftFail,
        "neutral" => AuthVerdict.Neutral,
        "none" => AuthVerdict.None,
        "temperror" => AuthVerdict.TempError,
        "permerror" => AuthVerdict.PermError,
        "policy" => AuthVerdict.Policy,
        _ => AuthVerdict.Other,
    };

    /// <summary>The topmost Received-SPF header (RFC 7208), for servers that write no Authentication-Results.</summary>
    private static AuthCheck? ReceivedSpf(IReadOnlyList<HeaderField> headers)
    {
        if (First(headers, "Received-SPF") is not { } value)
        {
            return null;
        }

        var (text, comments) = StripComments(value);
        var tokens = Tokens(text);
        if (tokens.Count == 0)
        {
            return null;
        }

        var properties = tokens.Skip(1).Select(t => t.TrimEnd(';').Split('=', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => Unquote(g.First()[1]));
        var domain = DomainOf(properties.GetValueOrDefault("envelope-from")) ?? properties.GetValueOrDefault("helo");
        return new AuthCheck(AuthMethod.Spf, VerdictOf(tokens[0]), domain?.ToLowerInvariant(), comments.FirstOrDefault());
    }

    /// <summary>Tags of a DKIM-Signature (RFC 6376 tag=value; list).</summary>
    private static Dictionary<string, string> Tags(string value) =>
        value.Split(';').Select(t => t.Split('=', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => string.Concat(g.First()[1].Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant());

    // ---- Received chain ----

    internal static List<RouteHop> ReadRoute(IReadOnlyList<HeaderField> headers)
    {
        // Each server adds its Received line on top: the oldest is the last one.
        var hops = All(headers, "Received").Reverse().Select(h => ParseReceived(h.Value) with { Raw = h.Raw.Length > 0 ? h.Raw : h.Value }).ToList();
        for (var i = 1; i < hops.Count; i++)
        {
            if (hops[i].Date is { } date && hops[i - 1].Date is { } before && date >= before)
            {
                hops[i] = hops[i] with { Delay = date - before };
            }
        }

        return hops;
    }

    /// <summary>One Received header; a header too costly to read gives an empty hop.</summary>
    internal static RouteHop ParseReceived(string value)
    {
        try
        {
            return ParseReceivedClauses(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return new RouteHop(null, null, null, null, null, null);
        }
    }

    private static RouteHop ParseReceivedClauses(string value)
    {
        var semicolon = LastIndexOutsideComments(value, ';');
        var clauses = semicolon < 0 ? value : value[..semicolon];
        var date = semicolon < 0 ? null : ParseDate(value[(semicolon + 1)..]);

        string? fromHost = null, reverse = null, ip = null, by = null, with = null;
        var fromMatch = FromClause().Match(clauses);
        if (fromMatch.Success)
        {
            fromHost = fromMatch.Groups["host"].Value.Trim('[', ']');
            var detail = fromMatch.Groups["detail"].Value;
            ip = IpOf(detail) ?? IpOf(fromMatch.Groups["host"].Value);
            var name = ReverseName().Match(detail);
            if (name.Success && !IPAddress.TryParse(name.Groups[1].Value, out _))
            {
                reverse = name.Groups[1].Value.TrimEnd('.');
            }
        }

        var byMatch = ByClause().Match(clauses);
        if (byMatch.Success)
        {
            by = byMatch.Groups[1].Value;
        }

        var withMatch = WithClause().Match(clauses);
        if (withMatch.Success)
        {
            with = withMatch.Groups[1].Value.Trim();
        }

        return new RouteHop(fromHost, reverse, ip, by, with, date)
        {
            Encrypted = EncryptionOf(with, clauses),
            IsPublicIp = ip is not null && IsPublic(ip),
        };
    }

    private static bool? EncryptionOf(string? protocol, string text)
    {
        if (text.Contains("version=TLS", StringComparison.OrdinalIgnoreCase) || text.Contains("using TLS", StringComparison.OrdinalIgnoreCase)
            || TlsVersion().IsMatch(text))
        {
            return true;
        }

        var word = protocol?.Split(' ', 2)[0].ToUpperInvariant();
        return word switch
        {
            "ESMTPS" or "ESMTPSA" or "LMTPS" or "LMTPSA" or "UTF8SMTPS" or "UTF8SMTPSA" or "HTTPS" => true,
            "SMTP" or "ESMTP" or "ESMTPA" or "UTF8SMTP" or "HTTP" => false,
            _ => null,
        };
    }

    private static string? IpOf(string text)
    {
        foreach (Match match in IpLiteral().Matches(text))
        {
            var candidate = match.Groups[1].Value;
            if (IPAddress.TryParse(candidate, out _))
            {
                return candidate;
            }
        }

        var bare = BareIpv4().Match(text);
        return bare.Success && IPAddress.TryParse(bare.Value, out _) ? bare.Value : null;
    }

    /// <summary>True for an address routed on the Internet (not private, loopback, link-local or shared).</summary>
    public static bool IsPublic(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address))
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return !(b[0] == 10 || b[0] == 0 || b[0] >= 224
                     || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                     || (b[0] == 192 && b[1] == 168)
                     || (b[0] == 169 && b[1] == 254)
                     || (b[0] == 100 && b[1] >= 64 && b[1] <= 127));
        }

        var bytes = address.GetAddressBytes();
        return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || (bytes[0] & 0xFE) == 0xFC);
    }

    private static string? OriginatingIp(IReadOnlyList<HeaderField> headers)
    {
        var value = First(headers, "X-Originating-IP");
        return value is null ? null : IpOf(value) ?? (IPAddress.TryParse(value.Trim(' ', '[', ']'), out _) ? value.Trim(' ', '[', ']') : null);
    }

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>An RFC 5322 date, tolerant of the variants servers write; null when it cannot be read.</summary>
    public static DateTimeOffset? ParseDate(string text)
    {
        Match match;
        try
        {
            match = DatePattern().Match(StripComments(text).Text);
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }

        if (!match.Success)
        {
            return null;
        }

        var month = Array.IndexOf(Months, match.Groups["month"].Value.ToLowerInvariant()[..3]) + 1;
        if (month == 0)
        {
            return null;
        }

        var zone = match.Groups["zone"].Value.ToUpperInvariant();
        var offset = zone switch
        {
            "" or "GMT" or "UT" or "UTC" or "Z" => TimeSpan.Zero,
            "EST" => TimeSpan.FromHours(-5),
            "EDT" => TimeSpan.FromHours(-4),
            "CST" => TimeSpan.FromHours(-6),
            "CDT" => TimeSpan.FromHours(-5),
            "MST" => TimeSpan.FromHours(-7),
            "MDT" => TimeSpan.FromHours(-6),
            "PST" => TimeSpan.FromHours(-8),
            "PDT" => TimeSpan.FromHours(-7),
            _ when zone.Length == 5 && (zone[0] == '+' || zone[0] == '-')
                   && int.TryParse(zone.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var h)
                   && int.TryParse(zone.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var m)
                   && h <= 14 && m < 60 => (zone[0] == '-' ? -1 : 1) * new TimeSpan(h, m, 0),
            _ => TimeSpan.Zero,
        };

        var year = int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture);
        year = year < 50 ? 2000 + year : year < 100 ? 1900 + year : year;
        var day = int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture);
        var hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture);
        var second = match.Groups["second"].Success ? int.Parse(match.Groups["second"].Value, CultureInfo.InvariantCulture) : 0;
        try
        {
            return new DateTimeOffset(year, month, day, hour, minute, Math.Min(second, 59), offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // ---- Addresses and domains ----

    private static string? First(IReadOnlyList<HeaderField> headers, string name) =>
        headers.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static IEnumerable<HeaderField> All(IReadOnlyList<HeaderField> headers, string name) =>
        headers.Where(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The address of a mailbox header ("Name &lt;a@b&gt;" or "a@b"), lower case; null when there is none.</summary>
    internal static string? AddressOf(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        var close = text.LastIndexOf('>');
        var open = close < 0 ? -1 : text.LastIndexOf('<', close);
        var address = open >= 0 ? text[(open + 1)..close] : StripComments(text).Text.Split(',')[0];
        address = address.Trim().Trim('"');
        return address.Contains('@', StringComparison.Ordinal) ? address.ToLowerInvariant() : null;
    }

    /// <summary>An address written in the display name of a From header ("support@bank.com" &lt;x@other&gt;).</summary>
    private static string? DisplayNameAddress(string from)
    {
        var open = from.LastIndexOf('<');
        if (open <= 0)
        {
            return null;
        }

        try
        {
            var match = EmbeddedAddress().Match(from[..open]);
            return match.Success ? match.Value.ToLowerInvariant() : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    internal static string? DomainOf(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        var at = address.LastIndexOf('@');
        var domain = (at >= 0 ? address[(at + 1)..] : address).Trim().Trim('>', '.', '"').ToLowerInvariant();
        return domain.Length == 0 || domain.Contains(' ', StringComparison.Ordinal) ? null : domain;
    }

    /// <summary>
    /// Relaxed alignment (DMARC): same organizational domain. Without the Public Suffix List, the
    /// organizational domain is the last two labels, three under common two-level suffixes (co.uk…).
    /// </summary>
    public static bool IsAligned(string? domain, string? fromDomain)
    {
        if (domain is null || fromDomain is null)
        {
            return false;
        }

        return string.Equals(OrganizationalDomain(domain), OrganizationalDomain(fromDomain), StringComparison.OrdinalIgnoreCase);
    }

    private static readonly HashSet<string> SecondLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "co", "com", "net", "org", "gov", "edu", "ac", "ne", "or", "go", "gouv", "asso", "nom", "ltd", "plc", "me", "biz", "info", "sch",
    };

    internal static string OrganizationalDomain(string domain)
    {
        var labels = domain.Trim('.').ToLowerInvariant().Split('.');
        if (labels.Length <= 2)
        {
            return string.Join('.', labels);
        }

        var keep = labels[^1].Length == 2 && SecondLevels.Contains(labels[^2]) ? 3 : 2;
        return string.Join('.', labels[^keep..]);
    }

    // ---- Small structured-header tokenizer ----

    private static (string Text, List<string> Comments) StripComments(string value)
    {
        var text = new StringBuilder(value.Length);
        var comments = new List<string>();
        var comment = new StringBuilder();
        var depth = 0;
        var quoted = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\\' && i + 1 < value.Length && (quoted || depth > 0))
            {
                (depth > 0 ? comment : text).Append(value[++i]);
                continue;
            }

            if (depth == 0 && c == '"')
            {
                quoted = !quoted;
                text.Append(c);
            }
            else if (!quoted && c == '(')
            {
                if (depth++ > 0)
                {
                    comment.Append(c);
                }
            }
            else if (!quoted && c == ')' && depth > 0)
            {
                if (--depth == 0)
                {
                    comments.Add(comment.ToString().Trim());
                    comment.Clear();
                    text.Append(' ');
                }
                else
                {
                    comment.Append(c);
                }
            }
            else
            {
                (depth > 0 ? comment : text).Append(c);
            }
        }

        return (text.ToString(), comments);
    }

    private static List<string> SplitOutsideQuotesAndComments(string value, char separator)
    {
        var parts = new List<string>();
        var start = 0;
        var depth = 0;
        var quoted = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\\')
            {
                i++;
            }
            else if (c == '"' && depth == 0)
            {
                quoted = !quoted;
            }
            else if (!quoted && c == '(')
            {
                depth++;
            }
            else if (!quoted && c == ')' && depth > 0)
            {
                depth--;
            }
            else if (!quoted && depth == 0 && c == separator)
            {
                parts.Add(value[start..i]);
                start = i + 1;
            }
        }

        parts.Add(value[start..]);
        return parts;
    }

    private static int LastIndexOutsideComments(string value, char wanted)
    {
        var found = -1;
        var depth = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '(')
            {
                depth++;
            }
            else if (value[i] == ')' && depth > 0)
            {
                depth--;
            }
            else if (depth == 0 && value[i] == wanted)
            {
                found = i;
            }
        }

        return found;
    }

    /// <summary>Whitespace-separated tokens, "a = b" joined as "a=b", quoted strings kept whole.</summary>
    private static List<string> Tokens(string text)
    {
        var raw = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                current.Append(c);
            }
            else if (!quoted && char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    raw.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            raw.Add(current.ToString());
        }

        var tokens = new List<string>();
        for (var i = 0; i < raw.Count; i++)
        {
            var token = raw[i];
            while ((token.EndsWith('=') || (i + 1 < raw.Count && raw[i + 1].StartsWith('='))) && i + 1 < raw.Count)
            {
                token += raw[++i];
            }

            tokens.Add(token);
        }

        return tokens;
    }

    private static string Unquote(string value)
    {
        var text = value.Trim();
        return text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;
    }

    [GeneratedRegex(@"^\s*from\s+(?<host>\S+)(?<detail>(?:\s*\([^()]*(?:\([^()]*\)[^()]*)*\))*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex FromClause();

    [GeneratedRegex(@"(?:^|\s|\))by\s+([^\s;()]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex ByClause();

    [GeneratedRegex(@"(?:^|\s|\))with\s+([^;()]+?)(?=\s+(?:id|for|via)\s|\s*\(|\s*$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex WithClause();

    [GeneratedRegex(@"\[(?:IPv6:)?([0-9A-Fa-f:.]+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex IpLiteral();

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex BareIpv4();

    [GeneratedRegex(@"\(\s*([A-Za-z0-9][A-Za-z0-9.-]*\.[A-Za-z]{2,}\.?)\s", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex ReverseName();

    [GeneratedRegex(@"\bTLS ?v?1[._]?[0-3]\b|\bTLSv1", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex TlsVersion();

    [GeneratedRegex(@"(?<day>\d{1,2})\s+(?<month>[A-Za-z]{3,})\s+(?<year>\d{2,4})\s+(?<hour>\d{1,2}):(?<minute>\d{2})(?::(?<second>\d{2}))?(?:\.\d+)?\s*(?<zone>[+-]\d{4}|[A-Za-z]{1,3})?", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex EmbeddedAddress();

}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>Pure rules on mail domains used by the account discovery.</summary>
public static class MailDomains
{
    private static readonly HashSet<string> GoogleDomains = new(StringComparer.OrdinalIgnoreCase) { "gmail.com", "googlemail.com" };

    private static readonly HashSet<string> MicrosoftBrands = new(StringComparer.OrdinalIgnoreCase) { "outlook", "hotmail", "live", "msn", "windowslive" };

    /// <summary>
    /// The ASCII (punycode), lower-case domain of an address, or null when the address is invalid.
    /// </summary>
    public static string? DomainOf(string? emailAddress)
    {
        if (!EmailAddress.TryParse(emailAddress, out var address))
        {
            return null;
        }

        var host = address!.Value[(address.Value.LastIndexOf('@') + 1)..];
        try
        {
            var ascii = new IdnMapping().GetAscii(host).ToLowerInvariant();
            return Uri.CheckHostName(ascii) == UriHostNameType.Dns ? ascii : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The OAuth provider of a consumer address (gmail.com, outlook.fr, hotmail.co.uk…).</summary>
    public static OAuthProvider? ProviderOfDomain(string? domain)
    {
        if (string.IsNullOrEmpty(domain))
        {
            return null;
        }

        if (GoogleDomains.Contains(domain))
        {
            return OAuthProvider.Google;
        }

        // brand.tld, brand.co.tld or brand.com.tld: never a third-party subdomain such as live.example.org.
        var labels = domain.Split('.');
        var isBrandDomain = labels.Length is 2 or 3
            && MicrosoftBrands.Contains(labels[0])
            && labels.Skip(1).All(label => label.Length is >= 2 and <= 3);
        return isBrandDomain ? OAuthProvider.Microsoft : null;
    }

    /// <summary>The OAuth provider hosting a domain, recognized from its mail exchanger (MX).</summary>
    public static OAuthProvider? ProviderOfMailExchanger(string? mailExchanger) => mailExchanger switch
    {
        null => null,
        _ when EndsWithDomain(mailExchanger, "google.com") || EndsWithDomain(mailExchanger, "googlemail.com") => OAuthProvider.Google,
        _ when EndsWithDomain(mailExchanger, "protection.outlook.com") => OAuthProvider.Microsoft,
        _ => null,
    };

    /// <summary>The OAuth provider owning a mail server proposed by a discovery source.</summary>
    public static OAuthProvider? ProviderOfServer(string host) => host.ToLowerInvariant() switch
    {
        "imap.gmail.com" or "imap.googlemail.com" => OAuthProvider.Google,
        "outlook.office365.com" or "imap-mail.outlook.com" or "outlook.live.com" => OAuthProvider.Microsoft,
        _ => null,
    };

    /// <summary>
    /// The registered domain of a host (mx1.mail.ovh.net → ovh.net, mx.example.co.uk → example.co.uk),
    /// approximated without a public suffix list: good enough to query the provider database.
    /// </summary>
    public static string? RegisteredDomain(string? host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return null;
        }

        var labels = host.TrimEnd('.').ToLowerInvariant().Split('.');
        if (labels.Length < 2)
        {
            return null;
        }

        var take = labels.Length >= 3 && labels[^1].Length == 2 && labels[^2].Length <= 3 ? 3 : 2;
        return string.Join('.', labels[^take..]);
    }

    /// <summary>The usual server names of a domain, encrypted connections only, best first.</summary>
    public static MailServerConfig CommonNames(string domain) => new(
        [
            new ServerEndpoint($"imap.{domain}", 993, TransportSecurity.SslOnConnect),
            new ServerEndpoint($"mail.{domain}", 993, TransportSecurity.SslOnConnect),
            new ServerEndpoint($"imap.{domain}", 143, TransportSecurity.StartTls),
            new ServerEndpoint($"mail.{domain}", 143, TransportSecurity.StartTls),
        ],
        [
            new ServerEndpoint($"smtp.{domain}", 465, TransportSecurity.SslOnConnect),
            new ServerEndpoint($"mail.{domain}", 465, TransportSecurity.SslOnConnect),
            new ServerEndpoint($"smtp.{domain}", 587, TransportSecurity.StartTls),
            new ServerEndpoint($"mail.{domain}", 587, TransportSecurity.StartTls),
        ]);

    /// <summary>True when <paramref name="host"/> is <paramref name="domain"/> or one of its subdomains.</summary>
    public static bool IsWithin(string host, string domain)
    {
        var trimmed = host.TrimEnd('.');
        return string.Equals(trimmed, domain, StringComparison.OrdinalIgnoreCase) || EndsWithDomain(trimmed, domain);
    }

    private static bool EndsWithDomain(string host, string domain) =>
        host.TrimEnd('.').EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Mail.Discovery;

/// <summary>
/// Reads a Mozilla autoconfig file (clientConfig 1.1, the format of autoconfig.&lt;domain&gt; and of
/// the ISPDB). Keeps IMAP and SMTP servers over SSL/TLS or STARTTLS only, SSL first; plain servers,
/// POP3 and DTDs are refused. Returns null when the document is unusable.
/// </summary>
internal static class AutoconfigParser
{
    /// <summary>Upper bound of an autoconfig document; real files are a few kilobytes.</summary>
    public const int MaxCharacters = 256 * 1024;

    /// <summary>Sign-in methods that take the account's password (OAuth2 is a sign-in in the browser, not one of them).</summary>
    private static readonly HashSet<string> PasswordMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "password-cleartext", "plain", "password-encrypted", "secure",
    };

    public static MailServerConfig? Parse(TextReader reader, string emailAddress)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxCharacters,
            IgnoreComments = true,
        };

        XDocument document;
        try
        {
            using var xml = XmlReader.Create(reader, settings);
            document = XDocument.Load(xml);
        }
        catch (XmlException)
        {
            return null;
        }

        var provider = document.Root?.Element("emailProvider");
        if (document.Root?.Name.LocalName != "clientConfig" || provider is null)
        {
            return null;
        }

        var at = emailAddress.LastIndexOf('@');
        var placeholders = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["%EMAILADDRESS%"] = emailAddress,
            ["%EMAILLOCALPART%"] = at > 0 ? emailAddress[..at] : emailAddress,
            ["%EMAILDOMAIN%"] = at > 0 ? emailAddress[(at + 1)..] : string.Empty,
        };

        var incoming = Servers(provider.Elements("incomingServer"), "imap", placeholders);
        var outgoing = Servers(provider.Elements("outgoingServer"), "smtp", placeholders);
        if (incoming.Count == 0 || outgoing.Count == 0)
        {
            return null;
        }

        return new MailServerConfig(
            incoming.Select(s => s.Endpoint).ToList(),
            outgoing.Select(s => s.Endpoint).ToList(),
            incoming[0].UserName);
    }

    private static List<(ServerEndpoint Endpoint, string? UserName)> Servers(
        IEnumerable<XElement> elements,
        string type,
        IReadOnlyDictionary<string, string> placeholders)
    {
        var servers = new List<(ServerEndpoint Endpoint, string? UserName, int Order)>();
        foreach (var element in elements.Where(e => string.Equals((string?)e.Attribute("type"), type, StringComparison.OrdinalIgnoreCase)))
        {
            var security = ((string?)element.Element("socketType"))?.Trim().ToUpperInvariant() switch
            {
                "SSL" => TransportSecurity.SslOnConnect,
                "STARTTLS" => TransportSecurity.StartTls,
                _ => (TransportSecurity?)null,
            };
            var methods = element.Elements("authentication").Select(a => a.Value.Trim()).ToList();
            var host = Expand((string?)element.Element("hostname"), placeholders);
            if (security is null
                || !int.TryParse((string?)element.Element("port"), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
                || (methods.Count > 0 && !methods.Any(PasswordMethods.Contains)))
            {
                continue;
            }

            var endpoint = new ServerEndpoint(host ?? string.Empty, port, security.Value);
            if (endpoint.Validate(ServerRole.Incoming).Count > 0)
            {
                continue;
            }

            var userName = Expand((string?)element.Element("username"), placeholders);
            servers.Add((endpoint, string.IsNullOrWhiteSpace(userName) ? null : userName, security == TransportSecurity.SslOnConnect ? 0 : 1));
        }

        return servers
            .Select((server, index) => (server, index))
            .OrderBy(s => s.server.Order).ThenBy(s => s.index)
            .Select(s => (s.server.Endpoint, s.server.UserName))
            .DistinctBy(s => s.Endpoint)
            .ToList();
    }

    private static string? Expand(string? value, IReadOnlyDictionary<string, string> placeholders)
    {
        if (value is null)
        {
            return null;
        }

        var expanded = value.Trim();
        foreach (var (key, replacement) in placeholders)
        {
            expanded = expanded.Replace(key, replacement, StringComparison.Ordinal);
        }

        return expanded;
    }
}

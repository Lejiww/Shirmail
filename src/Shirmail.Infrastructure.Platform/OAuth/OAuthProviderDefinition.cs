// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Platform.OAuth;

/// <summary>
/// Public endpoints and scopes of an OAuth provider. Scopes are the minimum for IMAP and SMTP,
/// plus <c>openid email profile</c> to learn which address signed in.
/// </summary>
/// <param name="MailScopes">Scopes without which IMAP and SMTP refuse the token; checked in the token response.</param>
/// <param name="RedirectHost">
/// Host written in the loopback redirect URI: Google expects the IP literal, Microsoft the name
/// <c>localhost</c> registered for public clients. The listener answers on both loopback addresses.
/// </param>
public sealed record OAuthProviderDefinition(
    Uri AuthorizationEndpoint,
    Uri TokenEndpoint,
    string Scope,
    string RedirectHost,
    IReadOnlyDictionary<string, string> ExtraAuthorizationParameters,
    IReadOnlyList<string> MailScopes)
{
    /// <summary>
    /// Scope of another service that reads the profile picture, asked for on the consent page
    /// only: mail tokens never carry it. Null when the mail token reads the profile (Google).
    /// </summary>
    public string? ProfileScope { get; init; }

    /// <summary>
    /// Scope of another service that holds the calendar, asked for on the consent page only.
    /// Null when the mail token reaches the calendar too (Google: its calendar scope is in <see cref="Scope"/>).
    /// </summary>
    public string? CalendarScope { get; init; }

    /// <summary>
    /// Endpoint that revokes a token (RFC 7009), used when an account is removed. Null when the
    /// provider has none for public clients (Microsoft: the user revokes access from their account).
    /// </summary>
    public Uri? RevocationEndpoint { get; init; }

    /// <summary>Every scope asked for on the consent page.</summary>
    public string ConsentScope => string.Join(' ', new[] { Scope, ProfileScope, CalendarScope }.Where(s => !string.IsNullOrEmpty(s)));

    public static OAuthProviderDefinition For(OAuthProvider provider) => provider switch
    {
        OAuthProvider.Google => new(
            new Uri("https://accounts.google.com/o/oauth2/v2/auth"),
            new Uri("https://oauth2.googleapis.com/token"),
            "openid email profile https://mail.google.com/ https://www.googleapis.com/auth/calendar",
            "127.0.0.1",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                // A refresh token is only issued with offline access, and again on a new sign-in only after consent.
                ["access_type"] = "offline",
                ["prompt"] = "consent",
            },
            ["https://mail.google.com/"])
        {
            RevocationEndpoint = new Uri("https://oauth2.googleapis.com/revoke"),
        },
        OAuthProvider.Microsoft => new(
            new Uri("https://login.microsoftonline.com/common/oauth2/v2.0/authorize"),
            new Uri("https://login.microsoftonline.com/common/oauth2/v2.0/token"),
            "openid email profile offline_access https://outlook.office.com/IMAP.AccessAsUser.All https://outlook.office.com/SMTP.Send",
            "localhost",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["prompt"] = "select_account",
            },
            ["https://outlook.office.com/IMAP.AccessAsUser.All", "https://outlook.office.com/SMTP.Send"])
        {
            ProfileScope = "https://graph.microsoft.com/User.Read",
            CalendarScope = "https://graph.microsoft.com/Calendars.ReadWrite",
        },
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };
}

/// <summary>
/// Client registration of this build with a provider. Desktop applications are public clients: the
/// Google "client secret" of a desktop client is not confidential (Google documents it as such) but
/// its token endpoint still requires it. Microsoft public clients have none.
/// </summary>
public sealed record OAuthClientRegistration(string ClientId, string? ClientSecret)
{
    public override string ToString() => $"OAuthClientRegistration({ClientId})";
}

/// <summary>
/// Reads the client registrations shipped next to the application, in an <c>oauth</c> folder:
/// <c>google-client.json</c> as downloaded from the Google Cloud console ("installed" client), and
/// <c>microsoft-client.json</c> as <c>{ "client_id": "…" }</c>. A missing or invalid file leaves the
/// provider unconfigured; no identifier is ever invented.
/// </summary>
public static class OAuthClientRegistrations
{
    public const string GoogleFile = "google-client.json";
    public const string MicrosoftFile = "microsoft-client.json";

    public static IReadOnlyDictionary<OAuthProvider, OAuthClientRegistration> Load(string directory)
    {
        var result = new Dictionary<OAuthProvider, OAuthClientRegistration>();
        if (Read(Path.Combine(directory, GoogleFile), "installed") is { } google)
        {
            result[OAuthProvider.Google] = google;
        }

        if (Read(Path.Combine(directory, MicrosoftFile), null) is { } microsoft)
        {
            result[OAuthProvider.Microsoft] = microsoft;
        }

        return result;
    }

    internal static OAuthClientRegistration? Read(string file, string? section)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            if (section is not null && !root.TryGetProperty(section, out root))
            {
                return null;
            }

            var id = root.TryGetProperty("client_id", out var idElement) && idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : null;
            var secret = root.TryGetProperty("client_secret", out var secretElement) && secretElement.ValueKind == JsonValueKind.String ? secretElement.GetString() : null;
            return string.IsNullOrWhiteSpace(id) ? null : new OAuthClientRegistration(id.Trim(), string.IsNullOrWhiteSpace(secret) ? null : secret);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

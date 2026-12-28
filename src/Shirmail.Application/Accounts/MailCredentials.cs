// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Accounts;

public enum CredentialKind
{
    Password,

    /// <summary>OAuth 2.0 access token, sent with SASL XOAUTH2.</summary>
    AccessToken,
}

/// <summary>
/// Login and secret (password or OAuth access token) for a mail server. Kept in memory only for
/// the duration of an operation; <see cref="ToString"/> never reveals the secret so it cannot
/// leak into logs.
/// </summary>
public sealed class MailCredentials
{
    public MailCredentials(string userName, string password)
        : this(userName, password, CredentialKind.Password)
    {
    }

    private MailCredentials(string userName, string secret, CredentialKind kind, DateTimeOffset? expiresAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentNullException.ThrowIfNull(secret);
        UserName = userName.Trim();
        Secret = secret;
        Kind = kind;
        ExpiresAt = expiresAt;
    }

    public string UserName { get; }

    /// <summary>The password or the access token, depending on <see cref="Kind"/>.</summary>
    public string Secret { get; }

    public CredentialKind Kind { get; }

    /// <summary>When the access token expires, and with it the connections signed in with it; null for a password.</summary>
    public DateTimeOffset? ExpiresAt { get; }

    public static MailCredentials FromAccessToken(string userName, string accessToken, DateTimeOffset? expiresAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        return new MailCredentials(userName, accessToken, CredentialKind.AccessToken, expiresAt);
    }

    public override string ToString() => "MailCredentials(***)";
}

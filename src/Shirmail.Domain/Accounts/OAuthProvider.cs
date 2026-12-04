// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Accounts;

/// <summary>Mail providers whose accounts sign in through OAuth 2.0 instead of a password.</summary>
public enum OAuthProvider
{
    Google = 1,
    Microsoft = 2,
}

/// <summary>Published IMAP and SMTP servers of each OAuth provider.</summary>
public static class OAuthProviderServers
{
    public static ServerEndpoint Incoming(OAuthProvider provider) => provider switch
    {
        OAuthProvider.Google => new ServerEndpoint("imap.gmail.com", 993, TransportSecurity.SslOnConnect),
        OAuthProvider.Microsoft => new ServerEndpoint("outlook.office365.com", 993, TransportSecurity.SslOnConnect),
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    public static ServerEndpoint Outgoing(OAuthProvider provider) => provider switch
    {
        OAuthProvider.Google => new ServerEndpoint("smtp.gmail.com", 465, TransportSecurity.SslOnConnect),
        OAuthProvider.Microsoft => new ServerEndpoint("smtp.office365.com", 587, TransportSecurity.StartTls),
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    /// <summary>
    /// True for a provider's SMTP server that copies every message it sends into the Sent folder
    /// by itself (Gmail, also with an app password): Shirmail must not append a second copy.
    /// </summary>
    public static bool StoresSentCopy(ServerEndpoint outgoing)
    {
        ArgumentNullException.ThrowIfNull(outgoing);
        return string.Equals(outgoing.Host.Trim().TrimEnd('.'), Outgoing(OAuthProvider.Google).Host, StringComparison.OrdinalIgnoreCase);
    }
}

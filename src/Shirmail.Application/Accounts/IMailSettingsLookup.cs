// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Accounts;

/// <summary>
/// Looks up published mail settings for a domain. Every method returns null when nothing usable
/// is found or the source cannot be reached; only cancellation through
/// <paramref name="cancellationToken"/> throws. Implementations fetch over HTTPS only, refuse
/// unencrypted servers, never send the password and never log the domain or the address.
/// </summary>
public interface IMailSettingsLookup
{
    /// <summary>The configuration file the domain publishes itself (autoconfig).</summary>
    Task<MailServerConfig?> FromDomainAsync(string domain, string emailAddress, CancellationToken cancellationToken);

    /// <summary>Mozilla's provider database: only the domain is sent.</summary>
    Task<MailServerConfig?> FromProviderDatabaseAsync(string domain, string emailAddress, CancellationToken cancellationToken);

    /// <summary>The domain's SRV records (RFC 6186 / RFC 8314).</summary>
    Task<MailServerConfig?> FromServiceRecordsAsync(string domain, CancellationToken cancellationToken);

    /// <summary>Host name of the domain's preferred mail exchanger (MX), without trailing dot.</summary>
    Task<string?> MailExchangerAsync(string domain, CancellationToken cancellationToken);
}

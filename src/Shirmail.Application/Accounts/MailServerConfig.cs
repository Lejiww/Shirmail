// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>
/// Servers proposed by one discovery source, best first. Only encrypted connections are ever
/// proposed. <see cref="UserName"/> is null when the user name is the email address.
/// </summary>
public sealed record MailServerConfig(
    IReadOnlyList<ServerEndpoint> Incoming,
    IReadOnlyList<ServerEndpoint> Outgoing,
    string? UserName = null);

/// <summary>Where the settings of a new account were found, as a translatable code.</summary>
public enum DiscoverySource
{
    /// <summary>A Google or Microsoft account, recognized from the address or the domain's mail servers.</summary>
    KnownProvider,

    /// <summary>The configuration file published by the domain itself (autoconfig, over HTTPS).</summary>
    DomainConfig,

    /// <summary>The domain's DNS service records (RFC 6186).</summary>
    ServiceRecords,

    /// <summary>Mozilla's provider database (ISPDB), queried with the domain or its mail host's domain.</summary>
    ProviderDatabase,

    /// <summary>The usual server names of the domain (imap., mail., smtp.).</summary>
    CommonNames,
}

/// <summary>Step of the discovery currently running, reported so the user sees what happens.</summary>
public enum DiscoveryStep
{
    DomainSettings,
    ProviderDatabase,
    CommonNames,

    /// <summary>Candidate servers were found and are being tested with the password.</summary>
    TestingServers,
}

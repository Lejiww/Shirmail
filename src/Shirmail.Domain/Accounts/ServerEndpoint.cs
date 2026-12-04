// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Accounts;

/// <summary>Network location and security mode of a mail server.</summary>
public sealed record ServerEndpoint
{
    public ServerEndpoint(string host, int port, TransportSecurity security, string? pinnedCertificateSha256 = null)
    {
        Host = (host ?? string.Empty).Trim();
        Port = port;
        Security = security;
        PinnedCertificateSha256 = string.IsNullOrWhiteSpace(pinnedCertificateSha256)
            ? null
            : pinnedCertificateSha256.Replace(":", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant();
    }

    public string Host { get; }

    public int Port { get; }

    public TransportSecurity Security { get; }

    /// <summary>
    /// SHA-256 fingerprint of a certificate the user explicitly chose to trust although it failed
    /// validation (typically a self-hosted server). Only this exact certificate is accepted.
    /// </summary>
    public string? PinnedCertificateSha256 { get; }

    public ServerEndpoint WithPinnedCertificate(string? sha256) => new(Host, Port, Security, sha256);

    public IReadOnlyList<AccountValidationError> Validate(ServerRole role)
    {
        var errors = new List<AccountValidationError>();
        if (!IsValidHost(Host))
        {
            errors.Add(new AccountValidationError(role, AccountField.Host));
        }

        if (Port is < 1 or > 65535)
        {
            errors.Add(new AccountValidationError(role, AccountField.Port));
        }

        if (!Enum.IsDefined(Security))
        {
            errors.Add(new AccountValidationError(role, AccountField.Security));
        }

        if (PinnedCertificateSha256 is not null && !IsSha256Hex(PinnedCertificateSha256))
        {
            errors.Add(new AccountValidationError(role, AccountField.Certificate));
        }

        return errors;
    }

    private static bool IsValidHost(string host) =>
        host.Length is > 0 and <= 253
        && !host.Contains(' ', StringComparison.Ordinal)
        && Uri.CheckHostName(host) != UriHostNameType.Unknown;

    private static bool IsSha256Hex(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
}

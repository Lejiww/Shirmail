// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MailKit;
using MailKit.Security;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Mail;

/// <summary>
/// Applies Shirmail's TLS policy to a MailKit client: strict validation with revocation checks.
/// The only exception is a certificate whose SHA-256 fingerprint the user explicitly pinned.
/// </summary>
internal sealed class SecureConnection
{
    private readonly string? _pinnedSha256;

    public SecureConnection(ServerEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        _pinnedSha256 = endpoint.PinnedCertificateSha256;
    }

    public bool CertificateWasRejected => RejectedCertificate is not null;

    public ServerCertificateInfo? RejectedCertificate { get; private set; }

    public static SecureSocketOptions ToSocketOptions(TransportSecurity security) => security switch
    {
        TransportSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        TransportSecurity.StartTls => SecureSocketOptions.StartTls,
        _ => throw new ArgumentOutOfRangeException(nameof(security), security, "Unsupported transport security."),
    };

    public void Apply(IMailService client)
    {
        // A pinned certificate is self-managed by the user: revocation lists usually do not exist for it.
        client.CheckCertificateRevocation = _pinnedSha256 is null;
        client.ServerCertificateValidationCallback = Validate;
    }

    internal static string Sha256Fingerprint(X509Certificate certificate) =>
        Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

    private bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (certificate is null)
        {
            RejectedCertificate = new ServerCertificateInfo(string.Empty, string.Empty, default, default, string.Empty);
            return false;
        }

        var fingerprint = Sha256Fingerprint(certificate);
        if (_pinnedSha256 is not null
            && errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable) == false
            && CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(fingerprint),
                System.Text.Encoding.ASCII.GetBytes(_pinnedSha256)))
        {
            return true;
        }

        using var x509 = new X509Certificate2(certificate);
        RejectedCertificate = new ServerCertificateInfo(
            x509.Subject,
            x509.Issuer,
            new DateTimeOffset(x509.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(x509.NotAfter.ToUniversalTime(), TimeSpan.Zero),
            fingerprint);
        return false;
    }
}

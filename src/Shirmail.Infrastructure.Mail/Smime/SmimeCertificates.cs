// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Asn1.X509;
using Shirmail.Application.Smime;
using BcCertificate = Org.BouncyCastle.X509.X509Certificate;

namespace Shirmail.Infrastructure.Mail.Smime;

/// <summary>Authorities the user chose to trust in Shirmail, and revocation lists imported by the user.</summary>
internal sealed record TrustMaterial(IReadOnlyList<byte[]> Anchors, IReadOnlyList<byte[]> RevocationLists)
{
    public static TrustMaterial None { get; } = new([], []);
}

/// <summary>Reads certificates and checks their trust, without any network access.</summary>
internal static class SmimeCertificates
{
    private const string EmailProtection = "1.3.6.1.5.5.7.3.4";
    private const string AnyExtendedKeyUsage = "2.5.29.37.0";

    public static string Sha256Of(BcCertificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetEncoded()));

    public static SmimeCertificate Describe(BcCertificate certificate, bool hasPrivateKey)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var usage = certificate.GetKeyUsage(); // null: no restriction
        var extended = ExtendedUsages(certificate);
        var forMail = extended is null || extended.Contains(EmailProtection) || extended.Contains(AnyExtendedKeyUsage);
        var canSign = forMail && (usage is null || usage[0] || usage[1]); // digitalSignature, nonRepudiation
        var canEncrypt = forMail && (usage is null || usage[2] || usage[4]); // keyEncipherment, keyAgreement
        return new SmimeCertificate(
            Sha256Of(certificate),
            certificate.SubjectDN.ToString(),
            AddressesOf(certificate),
            certificate.IssuerDN.ToString(),
            new DateTimeOffset(DateTime.SpecifyKind(certificate.NotBefore, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(certificate.NotAfter, DateTimeKind.Utc)),
            canSign,
            canEncrypt,
            hasPrivateKey)
        {
            Der = certificate.GetEncoded(),
        };
    }

    private static HashSet<string>? ExtendedUsages(BcCertificate certificate)
    {
        var list = certificate.GetExtendedKeyUsage();
        return list is null ? null : [.. list.Select(o => o.Id)];
    }

    /// <summary>The addresses a certificate is for: rfc822Name entries of the alternative names, then emailAddress of the subject.</summary>
    public static IReadOnlyList<string> AddressesOf(BcCertificate certificate)
    {
        var addresses = new List<string>();
        var names = certificate.GetSubjectAlternativeNames();
        if (names is not null)
        {
            foreach (var entry in names)
            {
                if (entry.Count >= 2 && entry[0] is int tag && tag == GeneralName.Rfc822Name && entry[1] is string address)
                {
                    addresses.Add(address.Trim().ToLowerInvariant());
                }
            }
        }

        foreach (var value in certificate.SubjectDN.GetValueList(Org.BouncyCastle.Asn1.X509.X509Name.EmailAddress))
        {
            addresses.Add(value.Trim().ToLowerInvariant());
        }

        return [.. addresses.Where(a => a.Contains('@', StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Checks the chain of <paramref name="certificate"/> at <paramref name="at"/>: system authorities, then the ones the
    /// user added in Shirmail (<paramref name="anchors"/>); revocation lists already on the device only (never downloaded).
    /// </summary>
    public static SmimeTrustReport Evaluate(BcCertificate certificate, IEnumerable<BcCertificate> intermediates, TrustMaterial material, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(material);
        var known = intermediates.ToList();
        var report = EvaluateChain(certificate, known, material.Anchors, at);
        return report.Trust is SmimeTrust.Revoked or SmimeTrust.Invalid
            ? report
            : ApplyRevocationLists(report, certificate, known, material, at);
    }

    /// <summary>
    /// Revocation lists the user imported in Shirmail: a list signed by the certificate's issuer either names it
    /// (revoked) or proves, while current, that it was not revoked.
    /// </summary>
    private static SmimeTrustReport ApplyRevocationLists(SmimeTrustReport report, BcCertificate certificate, List<BcCertificate> intermediates, TrustMaterial material, DateTimeOffset at)
    {
        if (material.RevocationLists.Count == 0)
        {
            return report;
        }

        var issuers = intermediates
            .Concat(material.Anchors.Select(a => new Org.BouncyCastle.X509.X509CertificateParser().ReadCertificate(a)))
            .Where(c => c.SubjectDN.Equivalent(certificate.IssuerDN))
            .ToList();
        var parser = new Org.BouncyCastle.X509.X509CrlParser();
        foreach (var bytes in material.RevocationLists)
        {
            Org.BouncyCastle.X509.X509Crl crl;
            try
            {
                crl = parser.ReadCrl(bytes);
            }
            catch (Exception ex) when (ex is IOException or Org.BouncyCastle.Security.Certificates.CrlException or ArgumentException)
            {
                continue;
            }

            if (crl is null || !crl.IssuerDN.Equivalent(certificate.IssuerDN) || !issuers.Any(i => SignedBy(crl, i)))
            {
                continue;
            }

            if (crl.IsRevoked(certificate))
            {
                return new SmimeTrustReport(SmimeTrust.Revoked, true);
            }

            if (crl.NextUpdate is { } next && next >= at.UtcDateTime && crl.ThisUpdate <= at.UtcDateTime)
            {
                report = report with { RevocationChecked = true };
            }
        }

        return report;
    }

    private static bool SignedBy(Org.BouncyCastle.X509.X509Crl crl, BcCertificate issuer)
    {
        try
        {
            crl.Verify(issuer.GetPublicKey());
            return true;
        }
        catch (Exception ex) when (ex is Org.BouncyCastle.Security.InvalidKeyException or Org.BouncyCastle.Security.SignatureException or Org.BouncyCastle.Security.Certificates.CrlException or InvalidOperationException)
        {
            return false;
        }
    }

    private static SmimeTrustReport EvaluateChain(BcCertificate certificate, List<BcCertificate> intermediates, IReadOnlyList<byte[]> anchors, DateTimeOffset at)
    {
        using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetEncoded());
        var extra = intermediates.Select(c => X509CertificateLoader.LoadCertificate(c.GetEncoded())).ToList();
        try
        {
            var report = Build(leaf, extra, null, at);
            if (report.Trust == SmimeTrust.UnknownAuthority && anchors.Count > 0)
            {
                var roots = anchors.Select(a => X509CertificateLoader.LoadCertificate(a)).ToList();
                try
                {
                    report = Build(leaf, extra, roots, at);
                }
                finally
                {
                    roots.ForEach(r => r.Dispose());
                }
            }

            return report;
        }
        finally
        {
            extra.ForEach(c => c.Dispose());
        }
    }

    private static SmimeTrustReport Build(X509Certificate2 leaf, List<X509Certificate2> extra, List<X509Certificate2>? roots, DateTimeOffset at)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.Offline;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.EntireChain;
        chain.ChainPolicy.VerificationTime = at.UtcDateTime;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ExtraStore.AddRange(extra.ToArray());
        if (roots is not null)
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(roots.ToArray());
        }

        var valid = chain.Build(leaf);
        var flags = chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, s) => all | s.Status);
        var revocationChecked = (flags & (X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation)) == 0;
        if ((flags & X509ChainStatusFlags.Revoked) != 0)
        {
            return new SmimeTrustReport(SmimeTrust.Revoked, true);
        }

        if ((flags & X509ChainStatusFlags.NotTimeValid) != 0)
        {
            return new SmimeTrustReport(at.UtcDateTime < leaf.NotBefore.ToUniversalTime() ? SmimeTrust.NotYetValid : SmimeTrust.Expired, revocationChecked);
        }

        if ((flags & (X509ChainStatusFlags.NotSignatureValid | X509ChainStatusFlags.Cyclic | X509ChainStatusFlags.InvalidExtension
                      | X509ChainStatusFlags.InvalidBasicConstraints | X509ChainStatusFlags.NotValidForUsage | X509ChainStatusFlags.HasNotSupportedCriticalExtension
                      | X509ChainStatusFlags.InvalidNameConstraints | X509ChainStatusFlags.HasNotPermittedNameConstraint | X509ChainStatusFlags.HasExcludedNameConstraint)) != 0)
        {
            return new SmimeTrustReport(SmimeTrust.Invalid, revocationChecked);
        }

        if ((flags & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.ExplicitDistrust)) != 0)
        {
            return new SmimeTrustReport(SmimeTrust.UnknownAuthority, revocationChecked);
        }

        // Only "revocation unknown" can remain: trusted, with the revocation state said to be unchecked.
        var onlyRevocation = flags & ~(X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation);
        return valid || onlyRevocation == X509ChainStatusFlags.NoError
            ? new SmimeTrustReport(SmimeTrust.Trusted, revocationChecked)
            : new SmimeTrustReport(SmimeTrust.Invalid, revocationChecked);
    }
}

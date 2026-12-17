// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Shirmail.Application.Accounts;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>
/// A throw-away certificate authority for tests: everything lives in memory and in temporary folders, nothing is ever
/// added to the system certificate stores.
/// </summary>
internal sealed class SmimeTestPki : IDisposable
{
    public const string Password = "test-only-pfx-password";

    private long _serial = 1000;

    public SmimeTestPki(string name = "Shirmail Test Authority")
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        Authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-2), DateTimeOffset.UtcNow.AddYears(10));
    }

    public X509Certificate2 Authority { get; }

    public byte[] AuthorityDer => Authority.Export(X509ContentType.Cert);

    /// <summary>A personal certificate with its key, as a .p12 file protected by <see cref="Password"/>.</summary>
    public (byte[] Pfx, byte[] PublicDer, BigInteger Serial) Issue(
        string address,
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null,
        X509KeyUsageFlags usage = X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
        string password = Password)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={address}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.4")], false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddEmailAddress(address);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Authority, true, false));
        var serial = Interlocked.Increment(ref _serial);
        var serialBytes = BitConverter.GetBytes(serial);
        Array.Reverse(serialBytes);
        using var issued = request.Create(
            Authority,
            notBefore ?? DateTimeOffset.UtcNow.AddDays(-1),
            notAfter ?? DateTimeOffset.UtcNow.AddYears(1),
            serialBytes);
        using var withKey = issued.CopyWithPrivateKey(key);
        var pfx = withKey.ExportPkcs12(Pkcs12ExportPbeParameters.Pbes2Aes256Sha256, password);
        return (pfx, issued.Export(X509ContentType.Cert), new BigInteger(serialBytes, isUnsigned: true, isBigEndian: true));
    }

    /// <summary>A revocation list of the authority naming <paramref name="revoked"/>, valid for a week.</summary>
    public byte[] RevocationList(params BigInteger[] revoked)
    {
        var builder = new CertificateRevocationListBuilder();
        foreach (var serial in revoked)
        {
            builder.AddEntry(serial.ToByteArray(isUnsigned: true, isBigEndian: true), DateTimeOffset.UtcNow.AddHours(-1));
        }

        return builder.Build(Authority, BigInteger.One, DateTimeOffset.UtcNow.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, DateTimeOffset.UtcNow.AddHours(-1));
    }

    public void Dispose() => Authority.Dispose();
}

/// <summary>A credential store in memory.</summary>
internal sealed class MemoryVault : ISecretVault
{
    private readonly ConcurrentDictionary<string, string> _secrets = new();

    public bool Locked { get; set; }

    public IReadOnlyDictionary<string, string> Secrets => _secrets;

    public Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken)
    {
        ThrowIfLocked();
        _secrets[key.StoreName] = secret;
        return Task.CompletedTask;
    }

    public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken)
    {
        ThrowIfLocked();
        return Task.FromResult(_secrets.TryGetValue(key.StoreName, out var secret) ? secret : null);
    }

    public Task DeleteAsync(SecretKey key, CancellationToken cancellationToken)
    {
        ThrowIfLocked();
        _secrets.TryRemove(key.StoreName, out _);
        return Task.CompletedTask;
    }

    private void ThrowIfLocked()
    {
        if (Locked)
        {
            throw new SecretVaultUnavailableException("locked");
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using Shirmail.Application.Accounts;
using Shirmail.Application.Smime;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Mail.Smime;

/// <summary>A private key ready for use, in memory only for the time of one operation.</summary>
internal sealed record LoadedIdentity(X509Certificate Certificate, IReadOnlyList<X509Certificate> Chain, AsymmetricKeyParameter PrivateKey, bool SignsNewMessages, bool ReceivesEncryptedMessages);

/// <summary>
/// S/MIME keys and certificates in the profile folder. Each private key is stored as PKCS#8 encrypted with AES-256-GCM
/// (authenticated, bound to its account and certificate); the 256-bit key of an account lives in the system credential
/// store, so the files alone reveal nothing, and accounts never share a key. Import passwords are never kept.
/// Writes go through a temporary file then a rename: a failed import leaves the previous state as it was.
/// </summary>
public sealed class FileSmimeKeyStore : ISmimeKeyStore, IDisposable
{
    /// <summary>Largest certificate or key file read (real ones are a few kilobytes).</summary>
    public const int MaxFileBytes = 256 * 1024;

    private const byte KeyFormat = 1;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _root;
    private readonly ISecretVault _vault;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileSmimeKeyStore(string directory, ISecretVault vault, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _root = directory;
        _vault = vault;
        _time = time ?? TimeProvider.System;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<SmimeFilePreview> InspectAsync(byte[] file, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Length > MaxFileBytes)
        {
            return new SmimeFilePreview(SmimeFileError.TooLarge, SmimeFileKind.PublicCertificate, null, null);
        }

        var material = await TrustMaterialAsync(cancellationToken).ConfigureAwait(false);
        if (LooksLikePkcs12(file))
        {
            var (error, identity) = ReadPkcs12(file, password ?? string.Empty);
            if (identity is null)
            {
                return new SmimeFilePreview(error, SmimeFileKind.PersonalIdentity, null, null);
            }

            return new SmimeFilePreview(
                SmimeFileError.None,
                SmimeFileKind.PersonalIdentity,
                SmimeCertificates.Describe(identity.Certificate, true),
                SmimeCertificates.Evaluate(identity.Certificate, identity.Chain, material, _time.GetUtcNow()));
        }

        var certificate = ReadCertificate(file);
        return certificate is null
            ? new SmimeFilePreview(SmimeFileError.Unreadable, SmimeFileKind.PublicCertificate, null, null)
            : new SmimeFilePreview(SmimeFileError.None, SmimeFileKind.PublicCertificate, SmimeCertificates.Describe(certificate, false), SmimeCertificates.Evaluate(certificate, [], material, _time.GetUtcNow()));
    }

    public async Task<IReadOnlyList<SmimeIdentity>> ListIdentitiesAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        var entries = await ReadIdentitiesAsync(accountId, cancellationToken).ConfigureAwait(false);
        var material = await TrustMaterialAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var parser = new X509CertificateParser();
        return [.. entries.Select(e =>
        {
            var certificate = parser.ReadCertificate(Convert.FromBase64String(e.Certificate));
            var chain = e.Chain.Select(c => parser.ReadCertificate(Convert.FromBase64String(c))).ToList();
            return new SmimeIdentity(SmimeCertificates.Describe(certificate, true), SmimeCertificates.Evaluate(certificate, chain, material, now), e.Signs, e.Receives, e.AddedAt);
        })];
    }

    public async Task<SmimeIdentity> AddIdentityAsync(AccountId accountId, byte[] pkcs12, string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pkcs12);
        if (pkcs12.Length > MaxFileBytes)
        {
            throw new SmimeImportException(SmimeFileError.TooLarge);
        }

        var (error, identity) = ReadPkcs12(pkcs12, password ?? string.Empty);
        if (identity is null)
        {
            throw new SmimeImportException(error);
        }

        var described = SmimeCertificates.Describe(identity.Certificate, true);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? written = null;
        try
        {
            var protection = await ProtectionKeyAsync(accountId, create: true, cancellationToken).ConfigureAwait(false);
            var entries = (await ReadIdentitiesAsync(accountId, cancellationToken).ConfigureAwait(false)).ToList();
            var directory = AccountDirectory(accountId);
            Directory.CreateDirectory(directory);
            var keyFile = Path.Combine(directory, described.Sha256 + ".key");
            var keyBytes = PrivateKeyInfoFactory.CreatePrivateKeyInfo(identity.PrivateKey).GetEncoded();
            try
            {
                await WriteAtomicAsync(keyFile, Seal(protection!, keyBytes, accountId, described.Sha256), cancellationToken).ConfigureAwait(false);
                written = keyFile;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(keyBytes);
            }

            // The new certificate takes the roles its key allows; the ones it replaces stay to read older mail.
            entries.RemoveAll(e => e.Sha256 == described.Sha256);
            entries = [.. entries.Select(e => e with
            {
                Signs = e.Signs && !described.CanSign,
                Receives = e.Receives && !described.CanEncrypt,
            })];
            var entry = new IdentityEntry(
                described.Sha256,
                Convert.ToBase64String(identity.Certificate.GetEncoded()),
                [.. identity.Chain.Select(c => Convert.ToBase64String(c.GetEncoded()))],
                described.CanSign,
                described.CanEncrypt,
                _time.GetUtcNow());
            entries.Add(entry);
            await WriteIdentitiesAsync(accountId, entries, cancellationToken).ConfigureAwait(false);
            written = null;
            var material = await TrustMaterialAsync(cancellationToken).ConfigureAwait(false);
            return new SmimeIdentity(described, SmimeCertificates.Evaluate(identity.Certificate, identity.Chain, material, _time.GetUtcNow()), entry.Signs, entry.Receives, entry.AddedAt);
        }
        catch (SecretVaultUnavailableException ex)
        {
            throw new SmimeKeysUnavailableException("The credential store is unavailable", ex);
        }
        finally
        {
            if (written is not null && !await KnownAsync(accountId, described.Sha256).ConfigureAwait(false))
            {
                TryDelete(written);
            }

            _gate.Release();
        }
    }

    private async Task<bool> KnownAsync(AccountId accountId, string sha256)
    {
        var entries = await ReadIdentitiesAsync(accountId, CancellationToken.None).ConfigureAwait(false);
        return entries.Any(e => e.Sha256 == sha256);
    }

    public async Task SetRolesAsync(AccountId accountId, string? signingSha256, string? encryptionSha256, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await ReadIdentitiesAsync(accountId, cancellationToken).ConfigureAwait(false);
            var parser = new X509CertificateParser();
            var updated = entries.Select(e =>
            {
                var described = SmimeCertificates.Describe(parser.ReadCertificate(Convert.FromBase64String(e.Certificate)), true);
                return e with
                {
                    Signs = e.Sha256 == signingSha256 && described.CanSign,
                    Receives = e.Sha256 == encryptionSha256 && described.CanEncrypt,
                };
            }).ToList();
            await WriteIdentitiesAsync(accountId, updated, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteIdentityAsync(AccountId accountId, string sha256, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = (await ReadIdentitiesAsync(accountId, cancellationToken).ConfigureAwait(false)).ToList();
            if (entries.RemoveAll(e => e.Sha256 == sha256) > 0)
            {
                await WriteIdentitiesAsync(accountId, entries, cancellationToken).ConfigureAwait(false);
            }

            TryDelete(Path.Combine(AccountDirectory(accountId), SafeName(sha256) + ".key"));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAccountAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = AccountDirectory(accountId);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }

            await _vault.DeleteAsync(new SecretKey(accountId, SecretPurpose.SmimeKeyProtection), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<SmimeRecipientCertificate>> ListRecipientsAsync(CancellationToken cancellationToken)
    {
        var entries = await ReadJsonAsync<List<RecipientEntry>>(RecipientsFile, cancellationToken).ConfigureAwait(false) ?? [];
        var material = await TrustMaterialAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var parser = new X509CertificateParser();
        return [.. entries.Select(e =>
        {
            var certificate = parser.ReadCertificate(Convert.FromBase64String(e.Certificate));
            return new SmimeRecipientCertificate(e.Address, SmimeCertificates.Describe(certificate, false), SmimeCertificates.Evaluate(certificate, [], material, now), e.AddedAt);
        })];
    }

    public async Task<SmimeRecipientImport> AddRecipientAsync(string address, byte[] certificate, bool replace, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        ArgumentNullException.ThrowIfNull(certificate);
        var parsed = certificate.Length <= MaxFileBytes ? ReadCertificate(certificate) : null;
        if (parsed is null)
        {
            return new SmimeRecipientImport(SmimeRecipientImportStatus.NotUsable, null, null);
        }

        var described = SmimeCertificates.Describe(parsed, false);
        var normalized = address.Trim().ToLowerInvariant();
        if (!described.Covers(normalized) || !described.CanEncrypt)
        {
            return new SmimeRecipientImport(SmimeRecipientImportStatus.NotUsable, null, described);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await ReadJsonAsync<List<RecipientEntry>>(RecipientsFile, cancellationToken).ConfigureAwait(false) ?? [];
            if (entries.FirstOrDefault(e => e.Address == normalized) is { } existing)
            {
                var existingCertificate = new X509CertificateParser().ReadCertificate(Convert.FromBase64String(existing.Certificate));
                if (SmimeCertificates.Sha256Of(existingCertificate) == described.Sha256)
                {
                    return new SmimeRecipientImport(SmimeRecipientImportStatus.Added, null, described);
                }

                if (!replace)
                {
                    var material = await TrustMaterialAsync(cancellationToken).ConfigureAwait(false);
                    var current = new SmimeRecipientCertificate(
                        existing.Address,
                        SmimeCertificates.Describe(existingCertificate, false),
                        SmimeCertificates.Evaluate(existingCertificate, [], material, _time.GetUtcNow()),
                        existing.AddedAt);
                    return new SmimeRecipientImport(SmimeRecipientImportStatus.NeedsConfirmation, current, described);
                }

                entries.Remove(existing);
            }

            entries.Add(new RecipientEntry(normalized, Convert.ToBase64String(parsed.GetEncoded()), _time.GetUtcNow()));
            await WriteJsonAsync(RecipientsFile, entries, cancellationToken).ConfigureAwait(false);
            return new SmimeRecipientImport(SmimeRecipientImportStatus.Added, null, described);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RemoveRecipientAsync(string address, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await ReadJsonAsync<List<RecipientEntry>>(RecipientsFile, cancellationToken).ConfigureAwait(false) ?? [];
            if (entries.RemoveAll(e => string.Equals(e.Address, address.Trim(), StringComparison.OrdinalIgnoreCase)) > 0)
            {
                await WriteJsonAsync(RecipientsFile, entries, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SmimeDefaults> GetDefaultsAsync(AccountId accountId, CancellationToken cancellationToken) =>
        await ReadJsonAsync<SmimeDefaults>(Path.Combine(AccountDirectory(accountId), "defaults.json"), cancellationToken).ConfigureAwait(false) ?? SmimeDefaults.Off;

    public async Task SetDefaultsAsync(AccountId accountId, SmimeDefaults defaults, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteJsonAsync(Path.Combine(AccountDirectory(accountId), "defaults.json"), defaults, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<SmimeCertificate>> ListAuthoritiesAsync(CancellationToken cancellationToken)
    {
        var parser = new X509CertificateParser();
        var entries = await ReadJsonAsync<List<string>>(AuthoritiesFile, cancellationToken).ConfigureAwait(false) ?? [];
        return [.. entries.Select(e => SmimeCertificates.Describe(parser.ReadCertificate(Convert.FromBase64String(e)), false))];
    }

    public async Task<bool> AddAuthorityAsync(byte[] certificate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var parsed = certificate.Length <= MaxFileBytes ? ReadCertificate(certificate) : null;
        if (parsed is null || parsed.GetBasicConstraints() < 0)
        {
            return false;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await ReadJsonAsync<List<string>>(AuthoritiesFile, cancellationToken).ConfigureAwait(false) ?? [];
            var encoded = Convert.ToBase64String(parsed.GetEncoded());
            if (!entries.Contains(encoded))
            {
                entries.Add(encoded);
                await WriteJsonAsync(AuthoritiesFile, entries, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RemoveAuthorityAsync(string sha256, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var parser = new X509CertificateParser();
            var entries = await ReadJsonAsync<List<string>>(AuthoritiesFile, cancellationToken).ConfigureAwait(false) ?? [];
            if (entries.RemoveAll(e => SmimeCertificates.Sha256Of(parser.ReadCertificate(Convert.FromBase64String(e))) == sha256) > 0)
            {
                await WriteJsonAsync(AuthoritiesFile, entries, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> AddRevocationListAsync(byte[] revocationList, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revocationList);
        if (revocationList.Length > 16 * MaxFileBytes)
        {
            return false;
        }

        try
        {
            if (new X509CrlParser().ReadCrl(revocationList) is null)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or Org.BouncyCastle.Security.Certificates.CrlException or ArgumentException)
        {
            return false;
        }

        var directory = Path.Combine(_root, "crl");
        Directory.CreateDirectory(directory);
        await WriteAtomicAsync(Path.Combine(directory, Convert.ToHexString(SHA256.HashData(revocationList)) + ".crl"), revocationList, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>The account's identities with their private keys, for one operation. Empty when it has none.</summary>
    internal async Task<IReadOnlyList<LoadedIdentity>> LoadIdentitiesAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        var entries = await ReadIdentitiesAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (entries.Count == 0)
        {
            return [];
        }

        byte[]? protection;
        try
        {
            protection = await ProtectionKeyAsync(accountId, create: false, cancellationToken).ConfigureAwait(false);
        }
        catch (SecretVaultUnavailableException ex)
        {
            throw new SmimeKeysUnavailableException("The credential store is unavailable", ex);
        }

        if (protection is null)
        {
            throw new SmimeKeysUnavailableException("The key protecting this account's certificates is missing");
        }

        var parser = new X509CertificateParser();
        var loaded = new List<LoadedIdentity>();
        foreach (var entry in entries)
        {
            var path = Path.Combine(AccountDirectory(accountId), SafeName(entry.Sha256) + ".key");
            if (!File.Exists(path))
            {
                continue;
            }

            var sealedKey = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var keyBytes = Open(protection, sealedKey, accountId, entry.Sha256);
            try
            {
                loaded.Add(new LoadedIdentity(
                    parser.ReadCertificate(Convert.FromBase64String(entry.Certificate)),
                    [.. entry.Chain.Select(c => parser.ReadCertificate(Convert.FromBase64String(c)))],
                    PrivateKeyFactory.CreateKey(keyBytes),
                    entry.Signs,
                    entry.Receives));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(keyBytes);
            }
        }

        return loaded;
    }

    /// <summary>The certificates of the account, public part only (no key, no credential store access).</summary>
    internal async Task<IReadOnlyList<(X509Certificate Certificate, IReadOnlyList<X509Certificate> Chain, bool Signs, bool Receives)>> PublicIdentitiesAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        var parser = new X509CertificateParser();
        var entries = await ReadIdentitiesAsync(accountId, cancellationToken).ConfigureAwait(false);
        return [.. entries.Select(e => (
            parser.ReadCertificate(Convert.FromBase64String(e.Certificate)),
            (IReadOnlyList<X509Certificate>)[.. e.Chain.Select(c => parser.ReadCertificate(Convert.FromBase64String(c)))],
            e.Signs,
            e.Receives))];
    }

    internal async Task<X509Certificate?> RecipientCertificateAsync(string address, CancellationToken cancellationToken)
    {
        var normalized = address.Trim().ToLowerInvariant();
        var entries = await ReadJsonAsync<List<RecipientEntry>>(RecipientsFile, cancellationToken).ConfigureAwait(false) ?? [];
        return entries.FirstOrDefault(e => e.Address == normalized) is { } entry
            ? new X509CertificateParser().ReadCertificate(Convert.FromBase64String(entry.Certificate))
            : null;
    }

    internal async Task<TrustMaterial> TrustMaterialAsync(CancellationToken cancellationToken)
    {
        var anchors = (await ReadJsonAsync<List<string>>(AuthoritiesFile, cancellationToken).ConfigureAwait(false) ?? []).Select(Convert.FromBase64String).ToList();
        var crls = new List<byte[]>();
        var directory = Path.Combine(_root, "crl");
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.crl"))
            {
                crls.Add(await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false));
            }
        }

        return new TrustMaterial(anchors, crls);
    }

    private string RecipientsFile => Path.Combine(_root, "recipients.json");

    private string AuthoritiesFile => Path.Combine(_root, "authorities.json");

    private string AccountDirectory(AccountId accountId) => Path.Combine(_root, "accounts", accountId.ToString());

    private static string SafeName(string sha256) =>
        sha256.All(Uri.IsHexDigit) ? sha256 : throw new ArgumentException("Not a fingerprint", nameof(sha256));

    private Task<List<IdentityEntry>> ReadIdentitiesAsync(AccountId accountId, CancellationToken cancellationToken) =>
        ReadJsonAsync<List<IdentityEntry>>(Path.Combine(AccountDirectory(accountId), "identities.json"), cancellationToken)
            .ContinueWith(t => t.Result ?? [], cancellationToken, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

    private Task WriteIdentitiesAsync(AccountId accountId, List<IdentityEntry> entries, CancellationToken cancellationToken) =>
        WriteJsonAsync(Path.Combine(AccountDirectory(accountId), "identities.json"), entries, cancellationToken);

    private async Task<byte[]?> ProtectionKeyAsync(AccountId accountId, bool create, CancellationToken cancellationToken)
    {
        var key = new SecretKey(accountId, SecretPurpose.SmimeKeyProtection);
        var stored = await _vault.GetAsync(key, cancellationToken).ConfigureAwait(false);
        if (stored is not null)
        {
            return Convert.FromBase64String(stored);
        }

        if (!create)
        {
            return null;
        }

        var fresh = RandomNumberGenerator.GetBytes(32);
        await _vault.StoreAsync(key, Convert.ToBase64String(fresh), cancellationToken).ConfigureAwait(false);
        return fresh;
    }

    private static byte[] Associated(AccountId accountId, string sha256) => Encoding.UTF8.GetBytes($"Shirmail S/MIME key|{accountId}|{sha256}");

    internal static byte[] Seal(byte[] key, byte[] plain, AccountId accountId, string sha256)
    {
        var output = new byte[1 + 12 + 16 + plain.Length];
        output[0] = KeyFormat;
        var nonce = output.AsSpan(1, 12);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, output.AsSpan(29), output.AsSpan(13, 16), Associated(accountId, sha256));
        return output;
    }

    internal static byte[] Open(byte[] key, byte[] sealedKey, AccountId accountId, string sha256)
    {
        if (sealedKey.Length < 29 || sealedKey[0] != KeyFormat)
        {
            throw new SmimeKeysUnavailableException("Unknown key file format");
        }

        var plain = new byte[sealedKey.Length - 29];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(sealedKey.AsSpan(1, 12), sealedKey.AsSpan(29), sealedKey.AsSpan(13, 16), plain, Associated(accountId, sha256));
            return plain;
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new SmimeKeysUnavailableException("A key file was changed or belongs to another account", ex);
        }
    }

    private static bool LooksLikePkcs12(byte[] file)
    {
        // DER SEQUENCE whose first element is INTEGER 3 (PFX version), as opposed to a certificate (SEQUENCE of SEQUENCE) or PEM text.
        if (file.Length < 8 || file[0] != 0x30)
        {
            return false;
        }

        var offset = 1;
        int lengthBytes = (file[offset] & 0x80) != 0 ? file[offset] & 0x7F : 0;
        offset += 1 + lengthBytes;
        return offset + 2 < file.Length && file[offset] == 0x02 && file[offset + 1] == 0x01 && file[offset + 2] == 0x03;
    }

    private static (SmimeFileError Error, LoadedIdentity? Identity) ReadPkcs12(byte[] file, string password)
    {
        var store = new Pkcs12StoreBuilder().Build();
        try
        {
            using var stream = new MemoryStream(file, writable: false);
            store.Load(stream, password.ToCharArray());
        }
        catch (IOException ex) when (ex.Message.Contains("MAC", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            return (SmimeFileError.WrongPassword, null);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidCastException or InvalidOperationException or Org.BouncyCastle.Security.GeneralSecurityException or Org.BouncyCastle.Crypto.InvalidCipherTextException)
        {
            return (SmimeFileError.Unreadable, null);
        }

        var alias = store.Aliases.FirstOrDefault(store.IsKeyEntry);
        if (alias is null)
        {
            return (store.Aliases.Any() ? SmimeFileError.NoPrivateKey : SmimeFileError.NoCertificate, null);
        }

        var chain = store.GetCertificateChain(alias)?.Select(e => e.Certificate).ToList() ?? [];
        var certificate = store.GetCertificate(alias)?.Certificate ?? chain.FirstOrDefault();
        if (certificate is null)
        {
            return (SmimeFileError.NoCertificate, null);
        }

        var key = store.GetKey(alias).Key;
        return (SmimeFileError.None, new LoadedIdentity(certificate, [.. chain.Where(c => !c.Equals(certificate))], key, true, true));
    }

    /// <summary>A DER certificate, or the first certificate of a PEM file.</summary>
    internal static X509Certificate? ReadCertificate(byte[] file)
    {
        try
        {
            return new X509CertificateParser().ReadCertificate(file);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or Org.BouncyCastle.Security.Certificates.CertificateException or InvalidCastException)
        {
            return null;
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var stream = File.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            return await JsonSerializer.DeserializeAsync<T>(stream, Json, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task WriteJsonAsync<T>(string path, T value, CancellationToken cancellationToken) =>
        WriteAtomicAsync(path, JsonSerializer.SerializeToUtf8Bytes(value, Json), cancellationToken);

    private static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Left behind: unreadable without the account's protection key.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record IdentityEntry(string Sha256, string Certificate, IReadOnlyList<string> Chain, bool Signs, bool Receives, DateTimeOffset AddedAt);

    private sealed record RecipientEntry(string Address, string Certificate, DateTimeOffset AddedAt);
}

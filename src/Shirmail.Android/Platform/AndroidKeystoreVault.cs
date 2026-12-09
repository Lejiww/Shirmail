// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using SHA256 = System.Security.Cryptography.SHA256;
using System.Text;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using Shirmail.Application.Accounts;
using SecretKey = Shirmail.Application.Accounts.SecretKey;

namespace Shirmail.Android.Platform;

/// <summary>
/// <see cref="ISecretVault"/> on Android: each secret is encrypted with AES-GCM by a key of the Android
/// Keystore (hardware-backed where the device has it, never exportable) and written in the application's
/// private folder, under a name derived from its store name (no address, no host). No plain-text fallback.
/// </summary>
internal sealed class AndroidKeystoreVault : ISecretVault, IDisposable
{
    private const string KeyStoreName = "AndroidKeyStore";
    private const string KeyAlias = "Shirmail.Secrets.v1";
    private const string Transformation = "AES/GCM/NoPadding";
    private const int TagBits = 128;
    private const byte FormatVersion = 1;

    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AndroidKeystoreVault(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
    }

    public async Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secret);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var sealedSecret = Run(() =>
            {
                using var cipher = Cipher.GetInstance(Transformation)!;
                cipher.Init(CipherMode.EncryptMode, GetOrCreateKey());
                var iv = cipher.GetIV()!;
                var encrypted = cipher.DoFinal(Encoding.UTF8.GetBytes(secret))!;
                var output = new byte[2 + iv.Length + encrypted.Length];
                output[0] = FormatVersion;
                output[1] = (byte)iv.Length;
                iv.CopyTo(output, 2);
                encrypted.CopyTo(output, 2 + iv.Length);
                return output;
            });

            Directory.CreateDirectory(_directory);
            var path = PathOf(key);
            var temporary = path + ".tmp";
            await File.WriteAllBytesAsync(temporary, sealedSecret, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = PathOf(key);
            if (!File.Exists(path))
            {
                return null;
            }

            var stored = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            if (stored.Length < 2 || stored[0] != FormatVersion || stored.Length < 2 + stored[1])
            {
                throw new SecretVaultUnavailableException("A stored secret has an unknown format.");
            }

            return Run(() =>
            {
                var ivLength = stored[1];
                using var cipher = Cipher.GetInstance(Transformation)!;
                using var spec = new GCMParameterSpec(TagBits, stored[2..(2 + ivLength)]);
                cipher.Init(CipherMode.DecryptMode, GetOrCreateKey(), spec);
                return Encoding.UTF8.GetString(cipher.DoFinal(stored[(2 + ivLength)..])!);
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(SecretKey key, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            File.Delete(PathOf(key));
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private string PathOf(SecretKey key)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.StoreName)));
        return Path.Combine(_directory, name + ".secret");
    }

    private static IKey GetOrCreateKey()
    {
        var store = KeyStore.GetInstance(KeyStoreName)!;
        store.Load(null);
        if (store.GetKey(KeyAlias, null) is { } existing)
        {
            return existing;
        }

        using var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, KeyStoreName)!;
        using var spec = new KeyGenParameterSpec.Builder(KeyAlias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!
            .SetKeySize(256)!
            .SetRandomizedEncryptionRequired(true)!
            .Build();
        generator.Init(spec);
        return generator.GenerateKey()!;
    }

    /// <summary>Any failure of the Keystore or of the cipher is reported as an unavailable store, never as a missing secret.</summary>
    private static T Run<T>(Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or GeneralSecurityException or IOException)
        {
            throw new SecretVaultUnavailableException($"Android Keystore failure ({ex.GetType().Name}).", ex);
        }
    }
}

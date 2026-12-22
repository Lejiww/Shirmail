// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>An account as it is written to an accounts file, with the secret it signs in with.</summary>
public sealed record AccountBackupEntry
{
    public string DisplayName { get; init; } = string.Empty;

    public string EmailAddress { get; init; } = string.Empty;

    public string UserName { get; init; } = string.Empty;

    public AccountBackupServer? Incoming { get; init; }

    public AccountBackupServer? Outgoing { get; init; }

    /// <summary>Provider the account signs in through, or null for a password account.</summary>
    public OAuthProvider? OAuthProvider { get; init; }

    public bool SaveSentCopy { get; init; } = true;

    public string Signature { get; init; } = string.Empty;

    public string SignatureHtml { get; init; } = string.Empty;

    public bool SignatureOnReplies { get; init; } = true;

    public int? ColorIndex { get; init; }

    public int? SortOrder { get; init; }

    public bool NotifyNewMail { get; init; } = true;

    /// <summary>The notification settings of this account only (null: those shared by all accounts, or an older file).</summary>
    public AccountNotifications? Notifications { get; init; }

    public string MenuName { get; init; } = string.Empty;

    public AccountPictureKind Picture { get; init; }

    public bool UseGravatar { get; init; }

    /// <summary>Password of a password account (null: none was stored).</summary>
    public string? Password { get; init; }

    /// <summary>Refresh token of an account signed in through a provider (null: none was stored).</summary>
    public string? RefreshToken { get; init; }
}

public sealed record AccountBackupServer(string Host, int Port, TransportSecurity Security, string? PinnedCertificateSha256);

public enum AccountsBackupStatus
{
    Read,

    /// <summary>Not an accounts file: too large, not JSON, another marker, a newer format.</summary>
    NotABackup,

    /// <summary>The passphrase is not the one the file was written with, or the file was altered.</summary>
    WrongPassphrase,
}

public sealed record AccountsBackupContent(AccountsBackupStatus Status, IReadOnlyList<AccountBackupEntry> Accounts);

/// <summary>
/// The accounts of the application as a file carried to another device. Unlike a settings file it holds
/// secrets, so it is always encrypted with a passphrase the user chooses: AES-256-GCM under a key derived with
/// PBKDF2-HMAC-SHA256. Nothing about the accounts is readable without the passphrase, and a file altered or
/// opened with another passphrase is refused as a whole.
/// </summary>
public static class AccountsBackup
{
    public const string Marker = "accounts";

    public const int Format = 1;

    public const string FileExtension = ".shirmail-accounts.json";

    /// <summary>Shortest passphrase accepted to write a file.</summary>
    public const int MinPassphraseLength = 8;

    /// <summary>Formatted signatures carry their images: a file stays far below this.</summary>
    public const int MaxBytes = 64 * 1024 * 1024;

    /// <summary>Most accounts read from a file.</summary>
    public const int MaxAccounts = 200;

    public const int Iterations = 600_000;

    // A file asking for fewer derivations is too weak to be one of ours; one asking for far more would only stall the device.
    private const int MinIterations = 100_000;
    private const int MaxIterations = 5_000_000;
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const string KeyDerivation = "PBKDF2-SHA256";

    private static readonly byte[] AssociatedData = Encoding.ASCII.GetBytes("shirmail-accounts-1");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The name proposed for the file saved on a day.</summary>
    public static string FileName(DateTimeOffset now) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"shirmail-{now:yyyy-MM-dd}{FileExtension}");

    public static bool IsAcceptablePassphrase(string? passphrase) => passphrase is { Length: >= MinPassphraseLength };

    /// <summary>The accounts as the bytes of an encrypted accounts file.</summary>
    public static byte[] Write(IReadOnlyList<AccountBackupEntry> accounts, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        if (!IsAcceptablePassphrase(passphrase))
        {
            throw new ArgumentException("The passphrase is too short.", nameof(passphrase));
        }

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var plain = JsonSerializer.SerializeToUtf8Bytes(accounts, JsonOptions);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagBytes];
        var key = DeriveKey(passphrase, salt, Iterations);
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Encrypt(nonce, plain, cipher, tag, AssociatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }

        var envelope = new Envelope(Marker, Format, KeyDerivation, Iterations, Convert.ToBase64String(salt), Convert.ToBase64String(nonce), Convert.ToBase64String(tag), Convert.ToBase64String(cipher));
        return JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
    }

    /// <summary>The accounts of an accounts file. A file read back is untrusted until its passphrase has opened it.</summary>
    public static AccountsBackupContent Read(ReadOnlySpan<byte> content, string passphrase)
    {
        var notOne = new AccountsBackupContent(AccountsBackupStatus.NotABackup, []);
        if (content.IsEmpty || content.Length > MaxBytes)
        {
            return notOne;
        }

        Envelope? envelope;
        byte[] salt, nonce, tag, cipher;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(content, JsonOptions);
            if (envelope is not { Shirmail: Marker, Format: Format, Kdf: KeyDerivation, Iterations: >= MinIterations and <= MaxIterations }
                || envelope.Salt is null || envelope.Nonce is null || envelope.Tag is null || envelope.Data is null)
            {
                return notOne;
            }

            salt = Convert.FromBase64String(envelope.Salt);
            nonce = Convert.FromBase64String(envelope.Nonce);
            tag = Convert.FromBase64String(envelope.Tag);
            cipher = Convert.FromBase64String(envelope.Data);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return notOne;
        }

        if (salt.Length != SaltBytes || nonce.Length != NonceBytes || tag.Length != TagBytes)
        {
            return notOne;
        }

        var plain = new byte[cipher.Length];
        var key = DeriveKey(passphrase ?? string.Empty, salt, envelope.Iterations);
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, cipher, tag, plain, AssociatedData);
            var accounts = JsonSerializer.Deserialize<List<AccountBackupEntry>>(plain, JsonOptions);
            return accounts is null || accounts.Count > MaxAccounts || accounts.Any(a => a is null)
                ? notOne
                : new AccountsBackupContent(AccountsBackupStatus.Read, accounts);
        }
        catch (CryptographicException)
        {
            return new AccountsBackupContent(AccountsBackupStatus.WrongPassphrase, []);
        }
        catch (JsonException)
        {
            return notOne;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, 32);

    private sealed record Envelope(string? Shirmail, int Format, string? Kdf, int Iterations, string? Salt, string? Nonce, string? Tag, string? Data);
}

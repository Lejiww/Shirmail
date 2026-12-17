// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

public enum SecretPurpose
{
    Password,

    /// <summary>OAuth 2.0 refresh token. Access tokens are short-lived and stay in memory.</summary>
    RefreshToken,

    /// <summary>Key of the encrypted local database, one per user profile, not tied to an account.</summary>
    LocalDatabaseKey,

    /// <summary>Key protecting the S/MIME private keys of one account (they are stored encrypted with it).</summary>
    SmimeKeyProtection,
}

/// <summary>Identifies one secret of one account in the OS credential store.</summary>
public readonly record struct SecretKey(AccountId AccountId, SecretPurpose Purpose)
{
    /// <summary>Opaque, non-personal name used by the OS store (no address, no host).</summary>
    public string StoreName => Purpose == SecretPurpose.LocalDatabaseKey ? "Shirmail/LocalDatabase/Key" : $"Shirmail/{AccountId}/{Purpose}";

    /// <summary>The key of the encrypted local database.</summary>
    public static SecretKey LocalDatabase { get; } = new(default, SecretPurpose.LocalDatabaseKey);
}

/// <summary>
/// Port to the operating system credential store (Windows Credential Manager, macOS Keychain,
/// Linux Secret Service). There is no plain-text fallback: when the store is unavailable the
/// operation fails with <see cref="SecretVaultUnavailableException"/>.
/// </summary>
public interface ISecretVault
{
    Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken);

    /// <summary>Returns null when no secret is stored under <paramref name="key"/>.</summary>
    Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken);

    /// <summary>Deletes the secret; succeeds when it does not exist.</summary>
    Task DeleteAsync(SecretKey key, CancellationToken cancellationToken);
}

/// <summary>The OS credential store cannot be used (missing service, locked keyring, access denied).</summary>
public sealed class SecretVaultUnavailableException : Exception
{
    public SecretVaultUnavailableException()
    {
    }

    public SecretVaultUnavailableException(string message)
        : base(message)
    {
    }

    public SecretVaultUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

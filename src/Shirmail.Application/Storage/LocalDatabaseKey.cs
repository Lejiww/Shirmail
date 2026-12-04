// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;

namespace Shirmail.Application.Storage;

/// <summary>
/// The key that encrypts the local database: 256 random bits, kept only in the OS
/// credential store, created on first use. It never goes to a file, the database or the logs.
/// </summary>
public sealed partial class LocalDatabaseKey
{
    /// <summary>Length of the key in bytes (256 bits), written as 64 hexadecimal characters.</summary>
    public const int Bytes = 32;

    private readonly ISecretVault _vault;
    private readonly ILogger<LocalDatabaseKey> _logger;

    public LocalDatabaseKey(ISecretVault vault, ILogger<LocalDatabaseKey> logger)
    {
        _vault = vault;
        _logger = logger;
    }

    /// <summary>
    /// The stored key, or a new one stored first. Null when the credential store cannot be used:
    /// the caller then keeps an existing unencrypted database as it is, and never writes the key elsewhere.
    /// </summary>
    public async Task<string?> GetOrCreateAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (await _vault.GetAsync(SecretKey.LocalDatabase, cancellationToken).ConfigureAwait(false) is { Length: > 0 } stored)
            {
                return stored;
            }

            var created = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(Bytes));
            await _vault.StoreAsync(SecretKey.LocalDatabase, created, cancellationToken).ConfigureAwait(false);

            // Read it back: a key the store did not keep would lock the database at the next start.
            var kept = await _vault.GetAsync(SecretKey.LocalDatabase, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(kept, created, StringComparison.Ordinal))
            {
                LogNotKept();
                return null;
            }

            LogCreated();
            return created;
        }
        catch (SecretVaultUnavailableException)
        {
            LogVaultUnavailable();
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Local database key created in the credential store")]
    private partial void LogCreated();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Local database key not kept by the credential store: the database stays unencrypted")]
    private partial void LogNotKept();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Credential store unavailable: the local database key cannot be read or created")]
    private partial void LogVaultUnavailable();
}

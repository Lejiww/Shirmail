// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Storage;

namespace Shirmail.Core.Tests.Application;

/// <summary>The key of the encrypted local database, kept only in the credential store.</summary>
public sealed class LocalDatabaseKeyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LocalDatabaseKey Create(ISecretVault vault) => new(vault, NullLogger<LocalDatabaseKey>.Instance);

    [Fact]
    public async Task A_random_256_bit_key_is_created_once_then_reused()
    {
        var vault = new MemoryVault();

        var first = await Create(vault).GetOrCreateAsync(Ct);
        var second = await Create(vault).GetOrCreateAsync(Ct);

        Assert.NotNull(first);
        Assert.Equal(LocalDatabaseKey.Bytes * 2, first.Length);
        Assert.True(first.All(char.IsAsciiHexDigitLower));
        Assert.Equal(first, second);
        Assert.Equal(first, vault.Items[SecretKey.LocalDatabase]);
        Assert.NotEqual(first, await Create(new MemoryVault()).GetOrCreateAsync(Ct)); // random, not derived
    }

    [Fact]
    public async Task No_key_when_the_credential_store_is_unavailable()
    {
        Assert.Null(await Create(new MemoryVault { Unavailable = true }).GetOrCreateAsync(Ct));
    }

    [Fact]
    public async Task No_key_when_the_store_does_not_keep_it()
    {
        Assert.Null(await Create(new ForgetfulVault()).GetOrCreateAsync(Ct));
    }

    [Fact]
    public void The_key_has_a_neutral_name_in_the_store_not_tied_to_an_account() =>
        Assert.Equal("Shirmail/LocalDatabase/Key", SecretKey.LocalDatabase.StoreName);

    private sealed class ForgetfulVault : ISecretVault
    {
        public Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task DeleteAsync(SecretKey key, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

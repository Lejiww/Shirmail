// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Platform.Secrets;

namespace Shirmail.Infrastructure.Tests.Platform;

/// <summary>Exercises the real OS credential store; skipped where none is reachable (headless Linux).</summary>
public sealed class SecretVaultTests
{
    [Fact]
    public async Task Os_vault_stores_reads_overwrites_and_deletes_a_secret()
    {
        var vault = SecretVaultFactory.CreateForCurrentPlatform();
        var key = new SecretKey(AccountId.New(), SecretPurpose.Password);
        var ct = TestContext.Current.CancellationToken;
        try
        {
            await vault.StoreAsync(key, "first-secret-é", ct);
        }
        catch (SecretVaultUnavailableException ex)
        {
            Assert.Skip($"No OS credential store available here: {ex.Message}");
        }

        try
        {
            Assert.Equal("first-secret-é", await vault.GetAsync(key, ct));
            await vault.StoreAsync(key, "second", ct);
            Assert.Equal("second", await vault.GetAsync(key, ct));
        }
        finally
        {
            await vault.DeleteAsync(key, ct);
        }

        Assert.Null(await vault.GetAsync(key, ct));
        await vault.DeleteAsync(key, ct); // deleting twice is fine
    }

    [Fact]
    public void Store_names_never_contain_personal_data()
    {
        var key = new SecretKey(AccountId.New(), SecretPurpose.Password);
        Assert.Matches("^Shirmail/[0-9a-f]{32}/Password$", key.StoreName);
    }
}

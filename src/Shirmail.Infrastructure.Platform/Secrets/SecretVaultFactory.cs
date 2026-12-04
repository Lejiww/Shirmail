// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;

namespace Shirmail.Infrastructure.Platform.Secrets;

/// <summary>Selects the OS credential store. Unsupported systems get a vault that always refuses.</summary>
public static class SecretVaultFactory
{
    public static ISecretVault CreateForCurrentPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsCredentialVault();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacKeychainVault();
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            return new LinuxSecretServiceVault();
        }

        return new UnavailableVault();
    }

    private sealed class UnavailableVault : ISecretVault
    {
        public Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken) =>
            throw new SecretVaultUnavailableException("No supported credential store on this system.");

        public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken) =>
            throw new SecretVaultUnavailableException("No supported credential store on this system.");

        public Task DeleteAsync(SecretKey key, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

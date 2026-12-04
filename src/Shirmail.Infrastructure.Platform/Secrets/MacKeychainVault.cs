// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Shirmail.Application.Accounts;

namespace Shirmail.Infrastructure.Platform.Secrets;

/// <summary>macOS login keychain (generic password items, service "Shirmail").</summary>
[SupportedOSPlatform("macos")]
internal sealed partial class MacKeychainVault : ISecretVault
{
    private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int ErrSecItemNotFound = -25300;
    private const int ErrSecDuplicateItem = -25299;
    private static readonly byte[] Service = Encoding.UTF8.GetBytes("Shirmail");

    public Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secret);
        cancellationToken.ThrowIfCancellationRequested();
        var account = Encoding.UTF8.GetBytes(key.StoreName);
        var data = Encoding.UTF8.GetBytes(secret);
        try
        {
            var status = SecKeychainAddGenericPassword(IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account, (uint)data.Length, data, IntPtr.Zero);
            if (status == ErrSecDuplicateItem)
            {
                status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account, out _, IntPtr.Zero, out var item);
                if (status == 0)
                {
                    try
                    {
                        status = SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)data.Length, data);
                    }
                    finally
                    {
                        CFRelease(item);
                    }
                }
            }

            if (status != 0)
            {
                throw new SecretVaultUnavailableException($"Keychain write failed (OSStatus {status}).");
            }
        }
        finally
        {
            Array.Clear(data);
        }

        return Task.CompletedTask;
    }

    public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var account = Encoding.UTF8.GetBytes(key.StoreName);
        var status = SecKeychainFindGenericPasswordData(IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account, out var length, out var data, IntPtr.Zero);
        if (status == ErrSecItemNotFound)
        {
            return Task.FromResult<string?>(null);
        }

        if (status != 0)
        {
            throw new SecretVaultUnavailableException($"Keychain read failed (OSStatus {status}).");
        }

        try
        {
            var bytes = new byte[length];
            Marshal.Copy(data, bytes, 0, (int)length);
            var secret = Encoding.UTF8.GetString(bytes);
            Array.Clear(bytes);
            return Task.FromResult<string?>(secret);
        }
        finally
        {
            _ = SecKeychainItemFreeContent(IntPtr.Zero, data);
        }
    }

    public Task DeleteAsync(SecretKey key, CancellationToken cancellationToken)
    {
        var account = Encoding.UTF8.GetBytes(key.StoreName);
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account, out _, IntPtr.Zero, out var item);
        if (status == ErrSecItemNotFound)
        {
            return Task.CompletedTask;
        }

        if (status != 0)
        {
            throw new SecretVaultUnavailableException($"Keychain lookup failed (OSStatus {status}).");
        }

        try
        {
            status = SecKeychainItemDelete(item);
            if (status != 0 && status != ErrSecItemNotFound)
            {
                throw new SecretVaultUnavailableException($"Keychain delete failed (OSStatus {status}).");
            }
        }
        finally
        {
            CFRelease(item);
        }

        return Task.CompletedTask;
    }

    [LibraryImport(SecurityFramework)]
    private static partial int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceNameLength, byte[] serviceName, uint accountNameLength, byte[] accountName, uint passwordLength, byte[] passwordData, IntPtr itemRef);

    [LibraryImport(SecurityFramework, EntryPoint = "SecKeychainFindGenericPassword")]
    private static partial int SecKeychainFindGenericPasswordData(IntPtr keychainOrArray, uint serviceNameLength, byte[] serviceName, uint accountNameLength, byte[] accountName, out uint passwordLength, out IntPtr passwordData, IntPtr itemRef);

    [LibraryImport(SecurityFramework)]
    private static partial int SecKeychainFindGenericPassword(IntPtr keychainOrArray, uint serviceNameLength, byte[] serviceName, uint accountNameLength, byte[] accountName, out uint passwordLength, IntPtr passwordData, out IntPtr itemRef);

    [LibraryImport(SecurityFramework)]
    private static partial int SecKeychainItemModifyAttributesAndData(IntPtr itemRef, IntPtr attrList, uint length, byte[] data);

    [LibraryImport(SecurityFramework)]
    private static partial int SecKeychainItemDelete(IntPtr itemRef);

    [LibraryImport(SecurityFramework)]
    private static partial int SecKeychainItemFreeContent(IntPtr attrList, IntPtr data);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(IntPtr handle);
}

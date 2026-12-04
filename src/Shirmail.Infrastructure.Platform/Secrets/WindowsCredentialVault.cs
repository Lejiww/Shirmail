// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Shirmail.Application.Accounts;

namespace Shirmail.Infrastructure.Platform.Secrets;

/// <summary>
/// The blobs of a secret in the Windows credential store: UTF-8 after a header, cut to fit the credentials. A blob
/// without the header is a secret written by an earlier version, in UTF-16.
/// </summary>
internal static class CredentialBlobs
{
    /// <summary>Largest blob of one credential (CRED_MAX_CREDENTIAL_BLOB_SIZE).</summary>
    internal const int MaxBlobBytes = 5 * 512;

    /// <summary>Most credentials one secret is cut into.</summary>
    internal const int MaxParts = 16;

    /// <summary>Start of a blob in UTF-8 parts: two zero bytes (never the start of a UTF-16 secret), "S8", then the number of parts.</summary>
    private static readonly byte[] Marker = [0x00, 0x00, (byte)'S', (byte)'8'];

    private static int HeaderLength => Marker.Length + 1;

    /// <summary>The blobs of a secret: UTF-8 after the header, cut to fit the credentials.</summary>
    public static IReadOnlyList<byte[]> Encode(string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        try
        {
            var firstCapacity = MaxBlobBytes - HeaderLength;
            var count = bytes.Length <= firstCapacity ? 1 : 1 + (int)Math.Ceiling((bytes.Length - firstCapacity) / (double)MaxBlobBytes);
            if (count > MaxParts)
            {
                throw new SecretVaultUnavailableException("The secret is too long for the Windows credential store.");
            }

            var parts = new List<byte[]>(count);
            var first = new byte[HeaderLength + Math.Min(bytes.Length, firstCapacity)];
            Marker.CopyTo(first, 0);
            first[Marker.Length] = (byte)count;
            bytes.AsSpan(0, first.Length - HeaderLength).CopyTo(first.AsSpan(HeaderLength));
            parts.Add(first);
            for (var offset = firstCapacity; offset < bytes.Length; offset += MaxBlobBytes)
            {
                parts.Add(bytes.AsSpan(offset, Math.Min(MaxBlobBytes, bytes.Length - offset)).ToArray());
            }

            return parts;
        }
        finally
        {
            Array.Clear(bytes);
        }
    }

    /// <summary>
    /// The secret from its first blob and, for a secret in parts, the others (by their index, null when missing).
    /// A blob without the header is a secret of an earlier version, in UTF-16.
    /// </summary>
    public static string Decode(byte[] first, Func<int, byte[]?> part)
    {
        if (first.Length < HeaderLength || !first.AsSpan(0, Marker.Length).SequenceEqual(Marker))
        {
            return Encoding.Unicode.GetString(first);
        }

        var count = first[Marker.Length];
        if (count is 0 or > MaxParts)
        {
            throw new SecretVaultUnavailableException("A secret of the Windows credential store is damaged.");
        }

        using var bytes = new MemoryStream();
        bytes.Write(first, HeaderLength, first.Length - HeaderLength);
        for (var i = 1; i < count; i++)
        {
            var next = part(i) ?? throw new SecretVaultUnavailableException("A part of a secret of the Windows credential store is missing.");
            bytes.Write(next);
            Array.Clear(next);
        }

        var buffer = bytes.GetBuffer();
        try
        {
            return Encoding.UTF8.GetString(buffer, 0, (int)bytes.Length);
        }
        finally
        {
            Array.Clear(buffer);
        }
    }
}

/// <summary>
/// Windows Credential Manager (generic credentials, protected by DPAPI for the current user). A secret is written
/// in UTF-8 after a small header; one longer than a credential can hold (2560 bytes) is cut into parts kept in
/// credentials of their own (<c>name/part1</c>, <c>name/part2</c>…). A secret written by an earlier version
/// (UTF-16, no header) is still read as it is.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsCredentialVault : ISecretVault
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secret);
        cancellationToken.ThrowIfCancellationRequested();
        var parts = CredentialBlobs.Encode(secret);
        try
        {
            // The other parts first: the first one, which gives their number, is written last.
            for (var i = parts.Count - 1; i >= 0; i--)
            {
                Write(PartName(key, i), parts[i]);
            }
        }
        finally
        {
            foreach (var part in parts)
            {
                Array.Clear(part);
            }
        }

        DeleteParts(key, parts.Count);
        return Task.CompletedTask;
    }

    private static string PartName(SecretKey key, int index) => index == 0 ? key.StoreName : $"{key.StoreName}/part{index}";

    /// <summary>Removes the parts from <paramref name="from"/> on (they follow each other: the first missing one ends them).</summary>
    private static void DeleteParts(SecretKey key, int from)
    {
        for (var i = Math.Max(1, from); i < CredentialBlobs.MaxParts && Delete(PartName(key, i)); i++)
        {
        }
    }

    /// <summary>Writes one credential (also used by tests to write a blob of an earlier version).</summary>
    internal static void Write(string name, byte[] blob)
    {
        var target = Marshal.StringToCoTaskMemUni(name);
        var user = Marshal.StringToCoTaskMemUni("Shirmail");
        var blobPointer = Marshal.AllocCoTaskMem(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, blobPointer, blob.Length);
            var credential = new NativeCredential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                UserName = user,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = blobPointer,
                Persist = CredPersistLocalMachine,
            };
            if (!CredWrite(in credential, 0))
            {
                throw new SecretVaultUnavailableException($"CredWrite failed (Win32 error {Marshal.GetLastPInvokeError()}).");
            }
        }
        finally
        {
            ZeroAndFree(blobPointer, blob.Length);
            Marshal.FreeCoTaskMem(target);
            Marshal.FreeCoTaskMem(user);
        }
    }

    public Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Read(key.StoreName) is not { } first)
        {
            return Task.FromResult<string?>(null);
        }

        try
        {
            return Task.FromResult<string?>(CredentialBlobs.Decode(first, i => Read(PartName(key, i))));
        }
        finally
        {
            Array.Clear(first);
        }
    }

    /// <summary>The blob of one credential, or null when there is none.</summary>
    private static byte[]? Read(string name)
    {
        if (!CredRead(name, CredTypeGeneric, 0, out var pointer))
        {
            var error = Marshal.GetLastPInvokeError();
            return error == ErrorNotFound ? null : throw new SecretVaultUnavailableException($"CredRead failed (Win32 error {error}).");
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
            var blob = new byte[credential.CredentialBlob == IntPtr.Zero ? 0 : (int)credential.CredentialBlobSize];
            if (blob.Length > 0)
            {
                Marshal.Copy(credential.CredentialBlob, blob, 0, blob.Length);
            }

            return blob;
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public Task DeleteAsync(SecretKey key, CancellationToken cancellationToken)
    {
        Delete(key.StoreName);
        DeleteParts(key, 1);
        return Task.CompletedTask;
    }

    /// <summary>Deletes one credential; false when there was none.</summary>
    private static bool Delete(string name)
    {
        if (CredDelete(name, CredTypeGeneric, 0))
        {
            return true;
        }

        var error = Marshal.GetLastPInvokeError();
        return error == ErrorNotFound ? false : throw new SecretVaultUnavailableException($"CredDelete failed (Win32 error {error}).");
    }

    private static void ZeroAndFree(IntPtr pointer, int length)
    {
        for (var i = 0; i < length; i++)
        {
            Marshal.WriteByte(pointer, i, 0);
        }

        Marshal.FreeCoTaskMem(pointer);
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(in NativeCredential credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void CredFree(IntPtr buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }
}

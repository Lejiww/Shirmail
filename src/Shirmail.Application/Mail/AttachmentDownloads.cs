// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Frozen;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>
/// Use case: write one attachment to a destination the user asked for (save dialog, Downloads, or
/// the temporary copy of a preview). Shirmail never runs an attachment by itself: opening one is an
/// explicit request, confirmed for files that can run code (<see cref="AttachmentOpening"/>).
/// The files downloaded last are kept in memory (<see cref="RecentAttachments"/>): asked for again, one comes at once,
/// even offline. What was decrypted is never kept: it is read again from the message on this device.
/// </summary>
public sealed class AttachmentDownloads
{
    private readonly IMailStore _store;
    private readonly MailAccess _access;
    private readonly Smime.ISmimeReader? _smime;
    private readonly RecentAttachments _recent = new();

    public AttachmentDownloads(IMailStore store, MailAccess access, Smime.ISmimeReader? smime = null)
    {
        _store = store;
        _access = access;
        _smime = smime;
    }

    public async Task<SyncReport> SaveAsync(AccountId accountId, MessageKey key, AttachmentInfo attachment, Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentNullException.ThrowIfNull(destination);
        var summary = await _store.GetMessageAsync(key, cancellationToken).ConfigureAwait(false);
        var folder = summary is null ? null : await _store.GetFolderAsync(summary.FolderId, cancellationToken).ConfigureAwait(false);
        if (summary is null || folder is null)
        {
            return new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError);
        }

        // A signed or encrypted message: its attachments are read from its original bytes, kept on this device.
        var cached = await _store.GetContentAsync(key, cancellationToken).ConfigureAwait(false);
        if (cached is { ProtectedMime: { } protectedMime } && _smime is not null)
        {
            return await SaveProtectedAsync(accountId, cached, protectedMime, attachment, destination, cancellationToken).ConfigureAwait(false);
        }

        // A message downloaded in one request knows its attachments, not yet their part numbers.
        var known = cached?.Attachments ?? [attachment];
        var index = IndexOf(known, attachment);
        if (attachment.PartSpecifier is null && index < 0)
        {
            // Not an attachment of this message: never fall back on another part.
            return new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError);
        }

        var kept = new RecentAttachments.Key(summary.FolderId, summary.UidValidity, summary.Uid, index, attachment);
        if (_recent.TryGet(kept, out var content))
        {
            await destination.WriteAsync(content, cancellationToken).ConfigureAwait(false);
            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            return new SyncReport(SyncStatus.Success);
        }

        return await _access.RunAsync(accountId, async (_, session, ct) =>
        {
            if (await session.SelectForReadingAsync(folder.Path, ct).ConfigureAwait(false) != summary.UidValidity)
            {
                return new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError);
            }

            var part = attachment.PartSpecifier
                       ?? (await AttachmentParts.ResolveAsync(session, summary.Uid, known, ct).ConfigureAwait(false)).ElementAtOrDefault(index)?.PartSpecifier;
            using var copying = new RecentAttachments.Copying(destination);
            if (part is null || !await session.CopyPartAsync(summary.Uid, part, copying, ct).ConfigureAwait(false))
            {
                return new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError);
            }

            await destination.FlushAsync(ct).ConfigureAwait(false);
            if (copying.Content is { } downloaded)
            {
                _recent.Keep(kept, downloaded);
            }

            return new SyncReport(SyncStatus.Success);
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SyncReport> SaveProtectedAsync(AccountId accountId, MessageContent cached, byte[] protectedMime, AttachmentInfo attachment, Stream destination, CancellationToken cancellationToken)
    {
        // An encrypted message caches no attachment list: it is the one shown, read again from the same bytes.
        var listed = cached.Attachments.Count > 0
            ? cached.Attachments
            : (await _smime!.ReadAsync(accountId, protectedMime, null, cancellationToken).ConfigureAwait(false)).Content?.Attachments ?? [];
        var index = IndexOf(listed, attachment);
        return index >= 0 && await _smime!.CopyAttachmentAsync(accountId, protectedMime, index, destination, cancellationToken).ConfigureAwait(false)
            ? new SyncReport(SyncStatus.Success)
            : new SyncReport(SyncStatus.ServerError, Accounts.ProbeOutcome.ProtocolError);
    }

    private static int IndexOf(IReadOnlyList<AttachmentInfo> attachments, AttachmentInfo attachment)
    {
        for (var i = 0; i < attachments.Count; i++)
        {
            if (attachments[i] == attachment)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Extensions of files that can run code, or make the system run it, when opened (programs,
    /// scripts, shortcuts, installers, disk images, documents with macros, add-ins) on Windows,
    /// macOS or Linux.
    /// </summary>
    private static readonly FrozenSet<string> Executable = new[]
    {
        // Programs and libraries
        ".exe", ".com", ".scr", ".pif", ".dll", ".cpl", ".ocx", ".sys", ".drv", ".msc", ".gadget", ".app", ".elf", ".run", ".appimage",
        // Scripts
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".psc1", ".vb", ".vbs", ".vbe", ".js", ".jse", ".mjs", ".wsf", ".wsh", ".wsc", ".sct",
        ".hta", ".jar", ".py", ".pyw", ".pl", ".rb", ".sh", ".bash", ".zsh", ".csh", ".ksh", ".command", ".tool", ".applescript", ".scpt", ".workflow",
        // Shortcuts and system settings
        ".lnk", ".url", ".scf", ".inf", ".reg", ".settingcontent-ms", ".library-ms", ".search-ms", ".desktop", ".webloc", ".chm", ".hlp", ".mht", ".mhtml", ".xbap",
        // Installers and packages
        ".msi", ".msp", ".mst", ".msix", ".msixbundle", ".appx", ".appxbundle", ".appref-ms", ".application", ".vsix", ".pkg", ".mpkg", ".deb", ".rpm", ".snap", ".flatpakref",
        // Disk images
        ".iso", ".img", ".vhd", ".vhdx", ".dmg",
        // Documents with macros and Office add-ins
        ".docm", ".dotm", ".xlsm", ".xltm", ".xlsb", ".xlam", ".xll", ".pptm", ".potm", ".ppsm", ".ppam", ".sldm", ".accde", ".mdb", ".mde", ".accdb",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a file can run code when opened; the UI warns about them.</summary>
    public static bool IsPotentiallyExecutable(string fileName)
    {
        // Windows ignores trailing dots and spaces: "invoice.exe. " opens as a program.
        var name = (fileName ?? string.Empty).Trim().TrimEnd('.', ' ');
        return Executable.Contains(Path.GetExtension(name));
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>How an attachment opens when the user asks to open it.</summary>
public enum AttachmentOpenMode
{
    /// <summary>A format a web view shows by itself (PDF, text, image, audio, video): shown in place of the message.</summary>
    Preview,

    /// <summary>Saved to the Downloads folder, then opened by the system's default application.</summary>
    System,

    /// <summary>A file that can run code: the user confirms, knowing the risk, before the system opens it.</summary>
    ConfirmThenSystem,
}

/// <summary>
/// Decides how an attachment opens. The preview shows the file in a locked web view (no script, no
/// request other than the file itself), so a misleading extension only gives a garbled preview, never
/// code execution. Files that can run code are never opened without an explicit confirmation.
/// </summary>
public static class AttachmentOpening
{
    // Shown by the web view as they are.
    private static readonly HashSet<string> Viewable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".txt", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".avif", ".ico", ".svg",
        ".htm", ".html", ".mp3", ".wav", ".ogg", ".oga", ".m4a", ".mp4", ".webm", ".ogv",
    };

    // Text under another name: previewed as plain text (a web view would offer to download them).
    private static readonly HashSet<string> TextLike = new(StringComparer.OrdinalIgnoreCase)
    {
        ".log", ".csv", ".tsv", ".md", ".json", ".xml", ".ini", ".cfg", ".conf", ".yaml", ".yml", ".ics", ".vcf", ".eml",
    };

    /// <summary>
    /// How <paramref name="attachment"/> opens. <paramref name="previewsPdf"/>: the web view of this system shows a PDF
    /// by itself (not the one of Android or of Linux, which would only offer to save it): otherwise the system opens it.
    /// </summary>
    public static AttachmentOpenMode ModeOf(AttachmentInfo attachment, bool previewsPdf = true)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        if (AttachmentDownloads.IsPotentiallyExecutable(attachment.FileName))
        {
            return AttachmentOpenMode.ConfirmThenSystem;
        }

        return PreviewExtension(attachment, previewsPdf) is null ? AttachmentOpenMode.System : AttachmentOpenMode.Preview;
    }

    /// <summary>
    /// Name of the temporary copy shown by the preview: the extension decides how the web view renders
    /// it, so text-like files get <c>.txt</c>. Null when the format has no preview.
    /// </summary>
    public static string? PreviewFileName(AttachmentInfo attachment, bool previewsPdf = true)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        if (PreviewExtension(attachment, previewsPdf) is not { } extension)
        {
            return null;
        }

        var name = string.IsNullOrWhiteSpace(attachment.FileName) ? "attachment" : attachment.FileName;
        return Path.GetExtension(name).Equals(extension, StringComparison.OrdinalIgnoreCase) ? name : name + extension;
    }

    private static string? PreviewExtension(AttachmentInfo attachment, bool previewsPdf)
    {
        var extension = PreviewExtension(attachment);
        return extension == ".pdf" && !previewsPdf ? null : extension;
    }

    private static string? PreviewExtension(AttachmentInfo attachment)
    {
        if (AttachmentDownloads.IsPotentiallyExecutable(attachment.FileName))
        {
            return null;
        }

        var extension = Path.GetExtension(attachment.FileName ?? string.Empty);
        if (Viewable.Contains(extension))
        {
            return extension;
        }

        if (TextLike.Contains(extension))
        {
            return ".txt";
        }

        // No known extension: the declared type decides, for the two common cases.
        return attachment.ContentType?.ToLowerInvariant() switch
        {
            "application/pdf" when extension.Length == 0 => ".pdf",
            "text/plain" when extension.Length == 0 => ".txt",
            _ => null,
        };
    }
}

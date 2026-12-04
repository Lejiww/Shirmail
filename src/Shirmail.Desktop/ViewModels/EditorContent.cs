// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Mail;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.ViewModels;

/// <summary>What the formatted editors (message, template) accept and how plain text enters them.</summary>
public static class EditorContent
{
    /// <summary>Largest image the editor accepts (PNG, JPEG, GIF or WebP), as in the editor page.</summary>
    public const long MaxInlineImageBytes = 2 * 1024 * 1024;

    /// <summary>
    /// An image chosen with "Insert an image", as a data URI for the editor; null when its type or size is
    /// not accepted.
    /// </summary>
    public static string? ImageDataUri(PickedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var type = file.ContentType.ToLowerInvariant();
        return type is "image/png" or "image/jpeg" or "image/gif" or "image/webp" && file.Content.LongLength <= MaxInlineImageBytes
            ? $"data:{type};base64,{Convert.ToBase64String(file.Content)}"
            : null;
    }

    /// <summary>Plain text as escaped paragraphs (a blank line separates two paragraphs).</summary>
    public static string TextToHtml(string text) =>
        string.IsNullOrEmpty(text)
            ? string.Empty
            : string.Concat(text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n").Select(p => $"<p>{ComposeRules.TextToHtml(p)}</p>"));
}

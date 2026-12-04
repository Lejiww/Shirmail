// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;

namespace Shirmail.Domain.Mail;

/// <summary>Pure text helpers shared by sync and display.</summary>
public static class MessageText
{
    public const int PreviewLength = 200;

    /// <summary>Collapses whitespace and control characters into a single-line preview.</summary>
    public static string ToPreview(string? text, int maxLength = PreviewLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, maxLength + 1));
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
            if (builder.Length >= maxLength)
            {
                break;
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Removes bidirectional override and other invisible formatting characters that can be used
    /// to disguise link targets or sender names. Line breaks and tabs are kept.
    /// </summary>
    public static string StripInvisibleControls(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var dangerous = c is '‪' or '‫' or '‬' or '‭' or '‮'
                or '⁦' or '⁧' or '⁨' or '⁩' or '‎' or '‏' or '؜';
            if (dangerous || (char.IsControl(c) && c is not '\n' and not '\r' and not '\t'))
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }
}

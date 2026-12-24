// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;

namespace Shirmail.Application.Mail;

/// <summary>Unicode normalization of text that comes from anywhere: a message, a name, what the user types.</summary>
public static class UnicodeText
{
    /// <summary>
    /// Letters and their accents apart (form D). The framework refuses text holding half an emoji (text cut, or read
    /// one <see cref="char"/> at a time) or a value that is no character: each of these becomes U+FFFD, which matches
    /// nothing, instead of an exception.
    /// </summary>
    public static string Decompose(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WellFormed(text).Normalize(NormalizationForm.FormD);
    }

    /// <summary><paramref name="text"/> itself when nothing is damaged, else a copy of the same length.</summary>
    private static string WellFormed(string text)
    {
        char[]? repaired = null;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]) || text[i] >= '\uFFFE')
            {
                repaired ??= text.ToCharArray();
                repaired[i] = '\uFFFD';
            }
        }

        return repaired is null ? text : new string(repaired);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.RegularExpressions;

namespace Shirmail.Desktop.Services;

/// <summary>An address written in a text: where it is, and the link it stands for.</summary>
public readonly record struct TextLink(int Start, int Length, string Address);

/// <summary>
/// Finds the web and mail addresses written in the text of a message, so that they show as links. The reader
/// page does the same in the web view (<c>reader.js</c>): both follow the same rules. A found link opens like
/// any other: the real address is shown first.
/// </summary>
public static partial class TextLinks
{
    /// <summary>Beyond this, a text is shown as it is: a message is not a list of thousands of links.</summary>
    private const int MaxLinks = 2000;

    private const string TrailingPunctuation = ".,;:!?'\"»”’*";

    [GeneratedRegex(@"\b(?:https?://|www\.)[^\s<>""]+|\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex Pattern();

    public static IReadOnlyList<TextLink> Find(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var links = new List<TextLink>();
        try
        {
            foreach (Match match in Pattern().Matches(text))
            {
                var written = Trim(match.Value);
                if (ToAddress(written) is { } address)
                {
                    links.Add(new TextLink(match.Index, written.Length, address));
                    if (links.Count >= MaxLinks)
                    {
                        break;
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // A text built to slow the search down: the links found so far are enough.
        }

        return links;
    }

    /// <summary>The punctuation of the sentence around an address is not part of it; a bracket it opened is.</summary>
    internal static string Trim(string written)
    {
        var end = written.Length;
        while (end > 0)
        {
            var last = written[end - 1];
            if (TrailingPunctuation.Contains(last, StringComparison.Ordinal))
            {
                end--;
                continue;
            }

            var opener = last switch { ')' => '(', ']' => '[', '}' => '{', _ => '\0' };
            if (opener != '\0' && Count(written.AsSpan(0, end), last) > Count(written.AsSpan(0, end), opener))
            {
                end--;
                continue;
            }

            break;
        }

        return written[..end];
    }

    private static int Count(ReadOnlySpan<char> text, char wanted) => text.Count(wanted);

    private static string? ToAddress(string written)
    {
        if (written.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return written.Length > 4 ? "https://" + written : null;
        }

        if (written.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || written.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return written.Length > written.IndexOf("//", StringComparison.Ordinal) + 2 ? written : null;
        }

        return written.Contains('@', StringComparison.Ordinal) ? "mailto:" + written : null;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using MimeKit.Text;

namespace Shirmail.Infrastructure.Mail;

/// <summary>
/// Reduces untrusted HTML to readable plain text with MimeKit's tokenizer. Scripts, styles and
/// hidden metadata are dropped; link targets are written next to their text so that a misleading
/// label cannot hide where a link goes. Nothing is fetched or executed.
/// </summary>
internal static class HtmlTextConverter
{
    private static readonly HashSet<string> SkippedContent = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "head", "title", "noscript", "template", "svg", "object", "iframe",
    };

    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "br", "li", "tr", "table", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "hr", "section", "article", "header", "footer", "ul", "ol",
    };

    public static string Convert(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var output = new StringBuilder(Math.Min(html.Length, 64 * 1024));
        using var reader = new StringReader(html);
        var tokenizer = new HtmlTokenizer(reader) { DecodeCharacterReferences = true };
        var skipDepth = 0;
        var links = new Stack<string?>();

        while (tokenizer.ReadNextToken(out var token))
        {
            switch (token)
            {
                case HtmlTagToken tag:
                    HandleTag(tag, output, links, ref skipDepth);
                    break;
                case HtmlDataToken data when skipDepth == 0:
                    AppendCollapsed(output, data.Data);
                    break;
            }
        }

        return Normalize(output.ToString());
    }

    private static void HandleTag(HtmlTagToken tag, StringBuilder output, Stack<string?> links, ref int skipDepth)
    {
        if (SkippedContent.Contains(tag.Name))
        {
            if (!tag.IsEmptyElement)
            {
                skipDepth = Math.Max(0, skipDepth + (tag.IsEndTag ? -1 : 1));
            }

            return;
        }

        if (skipDepth > 0)
        {
            return;
        }

        if (tag.Name.Equals("a", StringComparison.OrdinalIgnoreCase))
        {
            if (!tag.IsEndTag)
            {
                var href = tag.Attributes.FirstOrDefault(a => a.Name.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                links.Push(IsVisibleTarget(href) ? href : null);
            }
            else if (links.Count > 0 && links.Pop() is { } target)
            {
                output.Append(" <").Append(target).Append('>');
            }

            return;
        }

        if (tag.Name.Equals("img", StringComparison.OrdinalIgnoreCase) && !tag.IsEndTag)
        {
            // Remote images are never loaded; show their alternative text only.
            var alt = tag.Attributes.FirstOrDefault(a => a.Name.Equals("alt", StringComparison.OrdinalIgnoreCase))?.Value;
            if (!string.IsNullOrWhiteSpace(alt))
            {
                AppendCollapsed(output, $"[{alt.Trim()}]");
            }

            return;
        }

        if (BlockTags.Contains(tag.Name))
        {
            output.Append('\n');
            if (tag.Name.Equals("li", StringComparison.OrdinalIgnoreCase) && !tag.IsEndTag)
            {
                output.Append("• ");
            }
        }
        else if (tag.Name is "td" or "th" && !tag.IsEndTag)
        {
            output.Append('\t');
        }
    }

    private static bool IsVisibleTarget(string? href) =>
        !string.IsNullOrEmpty(href)
        && (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase));

    private static void AppendCollapsed(StringBuilder output, string text)
    {
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (output.Length > 0 && output[^1] is not ' ' and not '\n' and not '\t')
                {
                    output.Append(' ');
                }
            }
            else
            {
                output.Append(c);
            }
        }
    }

    private static string Normalize(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim(' ', '\t').Length == 0 ? string.Empty : l.TrimEnd());
        var builder = new StringBuilder(text.Length);
        var blank = 0;
        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                blank++;
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(blank > 0 ? "\n\n" : "\n");
            }

            builder.Append(line.TrimStart(' '));
            blank = 0;
        }

        return builder.ToString();
    }
}

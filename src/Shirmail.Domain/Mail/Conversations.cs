// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text;

namespace Shirmail.Domain.Mail;

/// <summary>
/// A conversation as shown in a list: its newest message stands for it.
/// <paramref name="Count"/> counts the messages of the whole conversation (every folder, copies once);
/// <paramref name="FolderKeys"/> are its messages in the listed folders, the ones list actions apply to.
/// </summary>
public sealed record Conversation(long ThreadId, int Count, int UnreadCount, bool IsFlagged, IReadOnlyList<MessageKey> FolderKeys);

/// <summary>How messages are grouped into conversations (RFC 5322 Message-ID, In-Reply-To, References).</summary>
public static class ConversationRules
{
    /// <summary>A reply found only by its subject joins a conversation at most this far apart in time.</summary>
    public static readonly TimeSpan SubjectWindow = TimeSpan.FromDays(60);

    /// <summary>At most this many references are followed (some messages carry hundreds).</summary>
    public const int MaxReferences = 50;

    private static readonly string[] ReplyPrefixes = ["re", "fw", "fwd", "tr", "réf", "ref", "aw", "wg", "sv", "vs", "antw", "rif", "r"];

    /// <summary>Message-ID without angle brackets and surrounding spaces; null when empty or oversized.</summary>
    public static string? NormalizeMessageId(string? id)
    {
        var value = id?.Trim().Trim('<', '>').Trim();
        return string.IsNullOrEmpty(value) || value.Length > 998 ? null : value;
    }

    /// <summary>Subject without reply and forward prefixes ("Re:", "TR :", "Fwd[2]:"), lowercased, single-spaced.</summary>
    public static string NormalizeSubject(string? subject)
    {
        var text = (subject ?? string.Empty).Trim();
        while (StripPrefix(text) is { } rest)
        {
            text = rest;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }
            }
            else
            {
                builder.Append(char.ToLower(c, CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString().Trim();
    }

    /// <summary>The subject starts with a reply or forward prefix.</summary>
    public static bool IsReplySubject(string? subject) => StripPrefix((subject ?? string.Empty).Trim()) is not null;

    private static string? StripPrefix(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon > 12)
        {
            return null;
        }

        var head = text[..colon].Trim();
        var bracket = head.IndexOfAny(['[', '(']);
        if (bracket > 0)
        {
            head = head[..bracket].Trim();
        }

        return ReplyPrefixes.Contains(head.ToLowerInvariant(), StringComparer.Ordinal) ? text[(colon + 1)..].TrimStart() : null;
    }
}

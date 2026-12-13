// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Mail;

/// <summary>What kind of mail a message is, read from its headers (Stacks, by kind of mail).</summary>
public enum MailKind
{
    /// <summary>Not read yet: a message cached before the kind was kept.</summary>
    Unknown = 0,

    /// <summary>Written by someone: no sign of a list or of an automatic sending.</summary>
    Person = 1,

    /// <summary>Sent to many with a way to unsubscribe (List-Unsubscribe), or by a list nobody can post to.</summary>
    Newsletter = 2,

    /// <summary>Sent by a program: Auto-Submitted, bulk precedence or a no-reply address.</summary>
    Notification = 3,

    /// <summary>A discussion list its members post to (List-Id with List-Post).</summary>
    MailingList = 4,
}

/// <summary>The headers that tell the kind of a message, as received.</summary>
public sealed record MailKindHeaders(string? ListId, string? ListPost, string? ListUnsubscribe, string? AutoSubmitted, string? Precedence);

public static class MailKinds
{
    // Local parts of addresses that nobody reads: their mail is sent by a program.
    private static readonly string[] AutomaticLocalParts =
    [
        "noreply", "no-reply", "no_reply", "donotreply", "do-not-reply", "do_not_reply", "notification", "notifications",
        "notify", "alert", "alerts", "mailer-daemon", "postmaster", "bounce", "bounces", "automated", "system",
    ];

    /// <summary>The kind of a message from its sender and its list and automatic-sending headers.</summary>
    public static MailKind Classify(string? fromAddress, MailKindHeaders headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var listId = Present(headers.ListId);
        if (listId && IsPostable(headers.ListPost))
        {
            return MailKind.MailingList;
        }

        if (Present(headers.ListUnsubscribe) || listId)
        {
            return MailKind.Newsletter;
        }

        if (Present(headers.AutoSubmitted) && !string.Equals(headers.AutoSubmitted!.Trim(), "no", StringComparison.OrdinalIgnoreCase))
        {
            return MailKind.Notification;
        }

        if (headers.Precedence?.Trim().ToLowerInvariant() is "bulk" or "junk" or "list")
        {
            return MailKind.Notification;
        }

        return IsAutomaticAddress(fromAddress) ? MailKind.Notification : MailKind.Person;
    }

    /// <summary>An address that nobody reads (no-reply, notifications…), whatever its domain.</summary>
    public static bool IsAutomaticAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.IndexOf('@', StringComparison.Ordinal) is not (> 0 and var at))
        {
            return false;
        }

        var local = address[..at].Trim().ToLowerInvariant();
        var plus = local.IndexOf('+', StringComparison.Ordinal);
        if (plus > 0)
        {
            local = local[..plus];
        }

        return AutomaticLocalParts.Any(part => local == part || local.StartsWith(part + ".", StringComparison.Ordinal)
                                               || local.StartsWith(part + "-", StringComparison.Ordinal) || local.EndsWith("-" + part, StringComparison.Ordinal));
    }

    // RFC 2369: "List-Post: NO" says that nobody posts to the list (an announcement list).
    private static bool IsPostable(string? listPost) =>
        Present(listPost) && !listPost!.Trim().StartsWith("NO", StringComparison.OrdinalIgnoreCase);

    private static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);
}

/// <summary>A mailing list as its List-Id header names it: <c>"Design guild" &lt;design-guild.lists.example.org&gt;</c>.</summary>
public sealed record MailingList(string Id, string? Name)
{
    /// <summary>The longest List-Id kept; a longer one is not a list identifier.</summary>
    public const int MaxLength = 300;

    /// <summary>Name to show: the list's own name, or its identifier.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;

    /// <summary>Reads a List-Id header; null when it holds no identifier.</summary>
    public static MailingList? Parse(string? header)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Length > MaxLength)
        {
            return null;
        }

        var text = header.Trim();
        var open = text.LastIndexOf('<');
        var close = text.LastIndexOf('>');
        string id;
        string? name;
        if (open >= 0 && close > open)
        {
            id = text[(open + 1)..close].Trim();
            name = text[..open].Trim().Trim('"').Trim();
        }
        else
        {
            id = text;
            name = null;
        }

        return id.Length == 0 || id.Any(char.IsWhiteSpace) ? null : new MailingList(id.ToLowerInvariant(), string.IsNullOrEmpty(name) ? null : name);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Domain.Mail;

/// <summary>Local identifier of a folder in the cache.</summary>
public readonly record struct FolderId(long Value);

/// <summary>Stable local identifier of a cached message (never the RFC Message-ID).</summary>
public readonly record struct MessageKey(long Value);

/// <summary>Role of a folder, from IMAP SPECIAL-USE or well-known names.</summary>
public enum SpecialFolder
{
    None,
    Inbox,
    Flagged,
    Snoozed,
    Sent,
    Drafts,
    Junk,
    Trash,
    Archive,
    All,
}

[Flags]
public enum MessageMarks
{
    None = 0,
    Seen = 1,
    Flagged = 2,
    Answered = 4,
    Draft = 8,
    Deleted = 16,
}

public sealed record MailboxAddress(string? Name, string Address)
{
    /// <summary>Name to display, falling back to the address.</summary>
    public string Label => string.IsNullOrWhiteSpace(Name) ? Address : Name.Trim();
}

public sealed record MailFolder(
    FolderId Id,
    AccountId AccountId,
    string Path,
    string Name,
    char? Delimiter,
    SpecialFolder Role,
    int UnreadCount,
    int TotalCount,
    bool IsSelectable)
{
    /// <summary>Display order used by the navigation: special folders first, then by path.</summary>
    public int SortRank => Role switch
    {
        SpecialFolder.Inbox => 0,
        SpecialFolder.Flagged => 1,
        SpecialFolder.Snoozed => 2,
        SpecialFolder.Sent => 3,
        SpecialFolder.Drafts => 4,
        SpecialFolder.Junk => 5,
        SpecialFolder.Trash => 6,
        SpecialFolder.Archive => 7,
        SpecialFolder.All => 8,
        _ => 100,
    };

    public bool IsSystem => Role != SpecialFolder.None;
}

/// <summary>Envelope and state of a cached message, as listed in the message list.</summary>
public sealed record MessageSummary(
    MessageKey Key,
    FolderId FolderId,
    uint Uid,
    uint UidValidity,
    string Subject,
    MailboxAddress? From,
    IReadOnlyList<MailboxAddress> To,
    DateTimeOffset Date,
    string Preview,
    MessageMarks Flags,
    bool HasAttachments,
    long Size)
{
    public bool IsUnread => !Flags.HasFlag(MessageMarks.Seen);

    public bool IsFlagged => Flags.HasFlag(MessageMarks.Flagged);

    public bool IsAnswered => Flags.HasFlag(MessageMarks.Answered);

    /// <summary>RFC 5322 Message-ID header, used to thread replies (never as an identifier).</summary>
    public string? MessageIdHeader { get; init; }

    /// <summary>Conversation the message belongs to (its own key until it is threaded).</summary>
    public long ThreadId { get; init; }

    /// <summary>Set when the summary stands for a conversation in a list.</summary>
    public Conversation? Conversation { get; init; }
}

public sealed record AttachmentInfo(string FileName, string ContentType, long Size, string? PartSpecifier);

/// <summary>Content of a message reduced to safe plain text for the reading pane.</summary>
/// <param name="Html">
/// Sanitized, self-contained HTML (no script, nothing fetched from the network), or null for a
/// plain-text message. <paramref name="PlainText"/> is always set (search, quoting, fallback).
/// </param>
/// <param name="BlockedRemoteImages">Remote images removed from <paramref name="Html"/> for privacy.</param>
public sealed record MessageContent(
    MessageKey Key,
    string PlainText,
    bool HadHtml,
    IReadOnlyList<MailboxAddress> Cc,
    IReadOnlyList<AttachmentInfo> Attachments,
    string? Html = null,
    int BlockedRemoteImages = 0)
{
    /// <summary>The calendar part of an invitation (untrusted iCalendar text, read by the calendar only), or null.</summary>
    public string? Calendar { get; init; }

    /// <summary>The List-Unsubscribe header of the message, as received (untrusted), or null.</summary>
    public string? ListUnsubscribe { get; init; }

    /// <summary>The list declares the one-click unsubscribe of RFC 8058.</summary>
    public bool OneClickUnsubscribe { get; init; }

    /// <summary>Signed or encrypted with S/MIME: the message is read again from <see cref="ProtectedMime"/> when shown.</summary>
    public MessageProtection Protection { get; init; }

    /// <summary>
    /// The original bytes of a protected message, kept as received (an encrypted message stays encrypted), or null.
    /// Its text and attachments are not cached when it is encrypted: they exist only while it is shown.
    /// </summary>
    public byte[]? ProtectedMime { get; init; }
}

/// <summary>S/MIME protection of a received message, read from its outer structure.</summary>
public enum MessageProtection
{
    None,

    /// <summary>multipart/signed or opaque signed data: readable, its signature checked when shown.</summary>
    SignedOnly,

    /// <summary>application/pkcs7-mime enveloped data: unreadable without the recipient's private key.</summary>
    Encrypted,
}

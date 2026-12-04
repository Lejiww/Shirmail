// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MailKit;
using MimeKit;

namespace Shirmail.Infrastructure.Mail;

/// <summary>
/// Which parts of a message are its attachments, the same way for a parsed message (MimeKit) and for
/// its IMAP BODYSTRUCTURE, so that both lists have the same order (a part is found by its position).
/// <para>
/// More than the parts marked <c>Content-Disposition: attachment</c>: many mailers send files without
/// it (photos from a phone, inline after the text; PDF from a scanner, with only a name). Every part
/// that is not the text of the message, an image shown inside its HTML, a signature or the
/// invitation read by the calendar, is an attachment: nothing the message carries is hidden.
/// </para>
/// </summary>
internal static class MessageAttachments
{
    // Cryptographic signatures and the control part of an encrypted message: not files of the user.
    private static readonly HashSet<string> TechnicalTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pkcs7-signature",
        "application/x-pkcs7-signature",
        "application/pgp-signature",
        "application/pgp-encrypted",
    };

    /// <summary>Attachments of a parsed message, in message order.</summary>
    public static IReadOnlyList<MimeEntity> Of(MimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var found = new List<MimeEntity>();
        if (message.Body is { } body)
        {
            Walk(body, parentIsRelated: false, message.HtmlBody, found);
        }

        return found;
    }

    /// <summary>
    /// Attachments of a message from its BODYSTRUCTURE, in message order. Without its HTML (the list
    /// of a folder), an image with a Content-ID inside multipart/related is taken as shown in the HTML.
    /// </summary>
    public static IReadOnlyList<BodyPartBasic> Of(BodyPart? body, string? html = null)
    {
        var found = new List<BodyPartBasic>();
        if (body is not null)
        {
            Walk(body, parentIsRelated: false, html, found);
        }

        return found;
    }

    private static void Walk(MimeEntity entity, bool parentIsRelated, string? html, List<MimeEntity> found)
    {
        switch (entity)
        {
            case Multipart multipart:
                var related = multipart.ContentType.IsMimeType("multipart", "related");
                foreach (var child in multipart)
                {
                    Walk(child, related, html, found);
                }

                break;
            case MessagePart:
                // A forwarded message: kept whole, as a .eml file.
                found.Add(entity);
                break;
            case MimePart part when IsAttachment(part.ContentType, part.ContentDisposition, part.ContentId, part.FileName, parentIsRelated, html):
                found.Add(part);
                break;
        }
    }

    private static void Walk(BodyPart part, bool parentIsRelated, string? html, List<BodyPartBasic> found)
    {
        switch (part)
        {
            case BodyPartMultipart multipart:
                var related = multipart.ContentType.IsMimeType("multipart", "related");
                foreach (var child in multipart.BodyParts)
                {
                    Walk(child, related, html, found);
                }

                break;
            case BodyPartMessage message:
                found.Add(message);
                break;
            case BodyPartBasic basic when IsAttachment(basic.ContentType, basic.ContentDisposition, basic.ContentId, basic.FileName, parentIsRelated, html):
                found.Add(basic);
                break;
        }
    }

    internal static bool IsAttachment(ContentType type, ContentDisposition? disposition, string? contentId, string? fileName, bool parentIsRelated, string? html)
    {
        if (disposition?.IsAttachment == true)
        {
            return true;
        }

        if (TechnicalTypes.Contains(type.MimeType))
        {
            return false;
        }

        var named = !string.IsNullOrWhiteSpace(fileName);
        if (!named && type.MediaType.Equals("text", StringComparison.OrdinalIgnoreCase)
            && (type.IsMimeType("text", "plain") || type.IsMimeType("text", "html") || type.IsMimeType("text", "calendar")
                || type.IsMimeType("text", "enriched") || type.IsMimeType("text", "watch-html")))
        {
            // The text of the message, one of its alternatives, or the invitation the calendar reads.
            return false;
        }

        return !IsShownInHtml(contentId, parentIsRelated, html);
    }

    /// <summary>An image of the HTML body (cid: link): shown inside the message, not listed again.</summary>
    private static bool IsShownInHtml(string? contentId, bool parentIsRelated, string? html)
    {
        if (string.IsNullOrWhiteSpace(contentId))
        {
            return false;
        }

        // Inside multipart/related, an image with a Content-ID belongs to the HTML; elsewhere only if the
        // HTML links to it (an address it percent-encodes counts as related only).
        if (parentIsRelated || html is null)
        {
            return parentIsRelated;
        }

        var id = HtmlMailSanitizer.NormalizeContentId(contentId);
        return id.Length > 0 && html.Contains("cid:" + id, StringComparison.OrdinalIgnoreCase);
    }
}

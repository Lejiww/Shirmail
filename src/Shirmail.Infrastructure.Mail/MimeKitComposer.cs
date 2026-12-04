// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MimeKit;
using MimeKit.Text;
using Shirmail.Application.Compose;
using Shirmail.Domain.Mail;
using MailboxAddress = MimeKit.MailboxAddress;

namespace Shirmail.Infrastructure.Mail;

/// <summary>Builds standard MIME (UTF-8 plain text, base64 attachments) with MimeKit.</summary>
public sealed partial class MimeKitComposer : IMimeComposer
{
    public (byte[] Transport, byte[] Archive) Compose(OutgoingMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var mime = Build(message);
        var archive = Serialize(mime);

        // The transported copy never carries Bcc: recipients are given to SMTP separately.
        mime.Bcc.Clear();
        return (Serialize(mime), archive);
    }

    private static MimeMessage Build(OutgoingMessage message)
    {
        var mime = new MimeMessage
        {
            MessageId = message.MessageId.Trim('<', '>'),
            Date = message.Date,
            Subject = message.Subject,
        };
        mime.From.Add(ToMime(message.From));
        mime.To.AddRange(message.To.Select(ToMime));
        mime.Cc.AddRange(message.Cc.Select(ToMime));
        mime.Bcc.AddRange(message.Bcc.Select(ToMime));
        if (!string.IsNullOrWhiteSpace(message.InReplyTo))
        {
            mime.InReplyTo = message.InReplyTo.Trim('<', '>');
        }

        foreach (var reference in message.References)
        {
            mime.References.Add(reference.Trim('<', '>'));
        }

        mime.Headers.Add(HeaderId.XMailer, "Shirmail");
        if (message.Calendar is { } calendar)
        {
            mime.Body = BuildInvitation(message, calendar);
            return mime;
        }

        if (!string.IsNullOrWhiteSpace(message.HtmlBody))
        {
            mime.Body = BuildFormatted(message);
            return mime;
        }

        var text = new TextPart(TextFormat.Plain);
        text.SetText(System.Text.Encoding.UTF8, NormalizeLineEndings(message.Body));
        if (message.Attachments.Count == 0)
        {
            mime.Body = text;
            return mime;
        }

        var mixed = new Multipart("mixed") { text };
        foreach (var attachment in message.Attachments)
        {
            mixed.Add(AttachmentPart(attachment));
        }

        mime.Body = mixed;
        return mime;
    }

    /// <summary>A file of the message: base64, as an attachment, with a safe file name.</summary>
    private static MimePart AttachmentPart(OutgoingAttachment attachment) =>
        new(ContentType.TryParse(attachment.ContentType, out var type) ? type : new ContentType("application", "octet-stream"))
        {
            Content = new MimeContent(new MemoryStream(attachment.Content, writable: false)),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            ContentTransferEncoding = ContentEncoding.Base64,
            FileName = MailKitImapSession.SafeFileName(attachment.FileName),
        };

    /// <summary>The HTML written in the editor as a complete document, with the default text style.</summary>
    private static string HtmlDocument(string body) =>
        $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"></head><body style=\"font-family: Arial, Helvetica, sans-serif; font-size: 14px; line-height: 1.5; color: #202124\">{body}</body></html>";

    /// <summary>
    /// Text and HTML alternatives; images pasted in the editor (data URIs) become inline parts
    /// referenced by cid:, which mail clients display (many block data: images).
    /// </summary>
    private static MimeEntity BuildFormatted(OutgoingMessage message)
    {
        var builder = new BodyBuilder { TextBody = NormalizeLineEndings(message.Body) };
        var index = 0;
        var html = DataImage().Replace(message.HtmlBody!, match =>
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(match.Groups["data"].Value);
            }
            catch (FormatException)
            {
                return match.Value;
            }

            var resource = builder.LinkedResources.Add($"image{++index}.{match.Groups["type"].Value.ToLowerInvariant().Replace("jpeg", "jpg", StringComparison.Ordinal)}", bytes, new ContentType("image", match.Groups["type"].Value.ToLowerInvariant()));
            resource.ContentId = MimeKit.Utils.MimeUtils.GenerateMessageId();
            return $"{match.Groups["prefix"].Value}cid:{resource.ContentId}{match.Groups["quote"].Value}";
        });
        builder.HtmlBody = HtmlDocument(html);
        foreach (var attachment in message.Attachments)
        {
            builder.Attachments.Add(AttachmentPart(attachment));
        }

        return builder.ToMessageBody();
    }

    /// <summary>
    /// iMIP (RFC 6047), in the shape every calendar client reads: the text and the calendar part as alternatives
    /// (the calendar part carries the method), and the same calendar again as an .ics file for the others.
    /// </summary>
    private static Multipart BuildInvitation(OutgoingMessage message, CalendarPart calendar)
    {
        var method = calendar.Method.Trim().ToUpperInvariant();
        var text = new TextPart(TextFormat.Plain);
        text.SetText(System.Text.Encoding.UTF8, NormalizeLineEndings(message.Body));
        var invitation = new TextPart("calendar");
        invitation.ContentType.Parameters.Add("method", method);
        invitation.SetText(System.Text.Encoding.UTF8, NormalizeLineEndings(calendar.Content));
        invitation.ContentTransferEncoding = ContentEncoding.Base64;
        var alternative = new MultipartAlternative { text };
        if (!string.IsNullOrWhiteSpace(message.HtmlBody))
        {
            // Written in the formatted editor: the HTML alternative too (pasted images stay out of invitations).
            var html = new TextPart(TextFormat.Html);
            html.SetText(System.Text.Encoding.UTF8, HtmlDocument(DataImage().Replace(message.HtmlBody, string.Empty)));
            alternative.Add(html);
        }

        alternative.Add(invitation);

        var file = new MimePart("application", "ics")
        {
            Content = new MimeContent(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(NormalizeLineEndings(calendar.Content)), writable: false)),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            ContentTransferEncoding = ContentEncoding.Base64,
            FileName = method == "CANCEL" ? "cancel.ics" : method == "REPLY" ? "reply.ics" : "invite.ics",
        };
        var mixed = new Multipart("mixed") { alternative, file };
        foreach (var attachment in message.Attachments)
        {
            mixed.Add(AttachmentPart(attachment));
        }

        return mixed;
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    [System.Text.RegularExpressions.GeneratedRegex("""(?<prefix>src\s*=\s*)(?<quote>["'])data:image/(?<type>png|jpeg|gif|webp);base64,(?<data>[A-Za-z0-9+/=\s]+)\k<quote>""", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex DataImage();

    private static MailboxAddress ToMime(Domain.Mail.MailboxAddress address) => new(address.Name ?? string.Empty, address.Address);

    /// <summary>RFC 5322 requires CRLF line endings whatever the platform.</summary>
    private static readonly FormatOptions WireFormat = CreateWireFormat();

    private static FormatOptions CreateWireFormat()
    {
        var options = FormatOptions.Default.Clone();
        options.NewLineFormat = NewLineFormat.Dos;
        return options;
    }

    private static byte[] Serialize(MimeMessage message)
    {
        using var stream = new MemoryStream();
        message.WriteTo(WireFormat, stream);
        return stream.ToArray();
    }
}

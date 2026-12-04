// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MailKit;
using MimeKit;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>Every file a message carries is listed, with or without "Content-Disposition: attachment".</summary>
public sealed class MessageAttachmentsTests
{
    private static MimePart File(string type, string? name, ContentDisposition? disposition = null, string? contentId = null)
    {
        var part = new MimePart(ContentType.Parse(type))
        {
            Content = new MimeContent(new MemoryStream([1, 2, 3])),
            ContentTransferEncoding = ContentEncoding.Base64,
        };
        if (name is not null)
        {
            part.ContentType.Name = name;
        }

        if (disposition is not null)
        {
            part.ContentDisposition = disposition;
        }

        if (contentId is not null)
        {
            part.ContentId = contentId;
        }

        return part;
    }

    private static MimeMessage Message(MimeEntity body) => new() { Subject = "Files", Body = body };

    private static string[] Names(MimeMessage message) =>
        [.. MessageAttachments.Of(message).Select(e => e is MimePart p ? p.FileName ?? p.ContentType.Name ?? "?" : "message")];

    [Fact]
    public void A_photo_sent_inline_after_the_text_is_an_attachment()
    {
        // As a phone sends it: multipart/mixed, the text, then the photo shown "inline" with a name.
        using var message = Message(new Multipart("mixed")
        {
            new TextPart("plain") { Text = "Here is the photo" },
            File("image/jpeg", "IMG_0042.jpeg", new ContentDisposition(ContentDisposition.Inline) { FileName = "IMG_0042.jpeg" }),
        });

        Assert.Equal(["IMG_0042.jpeg"], Names(message));
        Assert.Equal("attachment", MailKitImapSession.SafeFileName(null));
        Assert.Single(MailKitImapSession.AttachmentsOf(message));
    }

    [Fact]
    public void A_file_with_only_a_name_and_no_disposition_is_an_attachment()
    {
        using var message = Message(new Multipart("mixed")
        {
            new TextPart("plain") { Text = "Scan" },
            File("application/pdf", "scan.pdf"),
        });

        Assert.Equal(["scan.pdf"], Names(message));
        Assert.Equal("scan.pdf", MailKitImapSession.AttachmentsOf(message)[0].FileName);
    }

    [Fact]
    public void Images_shown_in_the_html_bodies_signatures_and_invitations_are_not_listed()
    {
        var related = new Multipart("related")
        {
            new TextPart("html") { Text = "<p>Hi</p><img src=\"cid:logo@shop\">" },
            File("image/png", "logo.png", new ContentDisposition(ContentDisposition.Inline), "logo@shop"),
        };
        var alternative = new Multipart("alternative") { new TextPart("plain") { Text = "Hi" }, related, new TextPart("calendar") { Text = "BEGIN:VCALENDAR" } };
        var signed = new Multipart("signed") { alternative, File("application/pkcs7-signature", "smime.p7s") };
        using var message = Message(new Multipart("mixed")
        {
            signed,
            File("application/pdf", "invoice.pdf", new ContentDisposition(ContentDisposition.Attachment) { FileName = "invoice.pdf" }),
        });

        Assert.Equal(["invoice.pdf"], Names(message));
    }

    [Fact]
    public void An_image_with_a_content_id_the_html_never_shows_is_listed()
    {
        using var message = Message(new Multipart("mixed")
        {
            new TextPart("html") { Text = "<p>No image here</p>" },
            File("image/png", "chart.png", contentId: "chart@report"),
        });

        Assert.Equal(["chart.png"], Names(message));
    }

    [Fact]
    public void A_forwarded_message_is_an_attachment()
    {
        var forwarded = new MimeMessage { Subject = "Original", Body = new TextPart("plain") { Text = "Original text" } };
        using var message = Message(new Multipart("mixed") { new TextPart("plain") { Text = "FYI" }, new MessagePart { Message = forwarded } });

        Assert.Equal(["message"], Names(message));
    }

    [Fact]
    public void The_server_structure_lists_the_same_parts_in_the_same_order()
    {
        // BODYSTRUCTURE of: multipart/mixed (text/plain, image/jpeg inline with a name, application/pdf with a name only).
        var photo = new BodyPartBasic(ContentType.Parse("image/jpeg; name=IMG_0042.jpeg"), "2") { ContentDisposition = new ContentDisposition(ContentDisposition.Inline) { FileName = "IMG_0042.jpeg" } };
        var scan = new BodyPartBasic(ContentType.Parse("application/pdf; name=scan.pdf"), "3");
        var body = new BodyPartMultipart(ContentType.Parse("multipart/mixed"), string.Empty);
        body.BodyParts.Add(new BodyPartText(ContentType.Parse("text/plain"), "1"));
        body.BodyParts.Add(photo);
        body.BodyParts.Add(scan);

        var parts = MessageAttachments.Of(body);

        Assert.Equal(["IMG_0042.jpeg", "scan.pdf"], parts.Select(p => p.FileName ?? p.ContentType.Name));
        Assert.Equal(["2", "3"], parts.Select(p => p.PartSpecifier));
    }
}

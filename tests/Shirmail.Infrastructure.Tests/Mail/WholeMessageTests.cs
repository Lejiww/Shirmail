// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MimeKit;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>A small message downloaded whole is read locally like part by part: same inline images, same limits.</summary>
public sealed class WholeMessageTests
{
    private static MimeMessage Newsletter(params (string ContentId, string MimeType, byte[] Data)[] images)
    {
        var builder = new BodyBuilder { HtmlBody = "<p>Hi</p><img src=\"cid:logo@shop\">", TextBody = "Hi" };
        foreach (var (contentId, mimeType, data) in images)
        {
            var image = builder.LinkedResources.Add(contentId, data, ContentType.Parse(mimeType));
            image.ContentId = contentId;
        }

        var message = new MimeMessage { Subject = "News", Body = builder.ToMessageBody() };
        message.From.Add(new MailboxAddress("Shop", "shop@example.org"));
        return message;
    }

    [Fact]
    public void Raster_images_referenced_by_content_id_become_data_addresses()
    {
        using var message = Newsletter(("logo@shop", "image/png", [1, 2, 3]));

        var images = MailKitImapSession.InlineImagesOf(message);

        Assert.Equal("data:image/png;base64,AQID", images[HtmlMailSanitizer.NormalizeContentId("logo@shop")]);
        Assert.Equal("<p>Hi</p><img src=\"cid:logo@shop\">", message.HtmlBody);
        Assert.Equal("Hi", message.TextBody);
    }

    [Fact]
    public void Svg_and_oversized_images_are_left_out()
    {
        using var message = Newsletter(
            ("vector@shop", "image/svg+xml", "<svg onload='x()'/>"u8.ToArray()),
            ("huge@shop", "image/jpeg", new byte[(2 * 1024 * 1024) + 1]));

        Assert.Empty(MailKitImapSession.InlineImagesOf(message));
    }
}

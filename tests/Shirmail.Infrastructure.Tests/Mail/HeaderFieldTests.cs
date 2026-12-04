// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using MimeKit;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>Headers as read from the server: the raw text keeps its folding, the value is unfolded and decoded.</summary>
public sealed class HeaderFieldTests
{
    [Fact]
    public void Folded_and_encoded_headers_keep_their_raw_text_and_give_a_readable_value()
    {
        const string section =
            "Received: from mail-out.shop.example (mail-out.shop.example [203.0.113.25])\r\n" +
            "\tby mx.example.org with ESMTPS id 4F1;\r\n" +
            "\tWed, 12 Nov 2026 10:22:33 +0100\r\n" +
            "From: =?UTF-8?Q?Am=C3=A9lie?= <amelie@shop.example>\r\n" +
            "Authentication-Results: mx.example.org; spf=pass smtp.mailfrom=shop.example;\r\n" +
            " dkim=pass header.d=shop.example; dmarc=pass header.from=shop.example\r\n" +
            "\r\n";
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(section));
        var headers = HeaderList.Load(stream, TestContext.Current.CancellationToken);

        var fields = headers.Select(MailKitImapSession.ToHeaderField).ToList();

        Assert.Equal(["Received", "From", "Authentication-Results"], fields.Select(f => f.Name));
        Assert.Equal("Received: from mail-out.shop.example (mail-out.shop.example [203.0.113.25])\r\n\tby mx.example.org with ESMTPS id 4F1;\r\n\tWed, 12 Nov 2026 10:22:33 +0100", fields[0].Raw);
        Assert.DoesNotContain('\n', fields[0].Value);
        Assert.Contains("Amélie", fields[1].Value, StringComparison.Ordinal);

        var report = MessageOrigin.Analyse(fields, "imap.example.org");
        Assert.Equal(OriginVerdict.Verified, report.Verdict);
        var hop = Assert.Single(report.Route);
        Assert.Equal(("203.0.113.25", "mx.example.org", true), (hop.FromIp, hop.ByHost, hop.Encrypted));
        Assert.Equal(new DateTimeOffset(2026, 11, 12, 10, 22, 33, TimeSpan.FromHours(1)), hop.Date);
    }
}

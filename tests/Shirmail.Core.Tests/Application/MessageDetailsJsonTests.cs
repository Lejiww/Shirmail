// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json;
using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

/// <summary>The saved JSON report: complete, stable codes, readable text, and the same shape for every message.</summary>
public sealed class MessageDetailsJsonTests
{
    private static readonly DateTimeOffset Sent = new(2026, 11, 13, 9, 0, 12, TimeSpan.Zero);
    private static readonly DateTimeOffset Generated = new(2026, 11, 13, 19, 30, 0, TimeSpan.FromHours(1));

    private static List<HeaderField> Forged() =>
    [
        new("Authentication-Results", "mx.example.org; spf=softfail (not permitted) smtp.mailfrom=relay.example; dkim=fail (bad signature) header.d=example.org header.s=k1; dmarc=fail (p=QUARANTINE) header.from=example.org", "Authentication-Results: mx.example.org; spf=softfail (not permitted)\r\n smtp.mailfrom=relay.example; dkim=fail (bad signature) header.d=example.org header.s=k1; dmarc=fail (p=QUARANTINE) header.from=example.org"),
        new("Received", "from relay.example (relay.example [198.51.100.7]) by mx.example.org with ESMTP id 77; Thu, 13 Nov 2026 09:00:12 +0000", "Received: from relay.example (relay.example [198.51.100.7])\r\n\tby mx.example.org with ESMTP id 77; Thu, 13 Nov 2026 09:00:12 +0000"),
        new("Received", "from pc ([192.168.1.20]) by relay.example with ESMTPSA id 12; Thu, 13 Nov 2026 08:59:40 +0000", "Received: from pc ([192.168.1.20]) by relay.example with ESMTPSA id 12; Thu, 13 Nov 2026 08:59:40 +0000"),
        new("From", "\"sophie@example.org\" <sophie@relay.example>", "From: \"sophie@example.org\" <sophie@relay.example>"),
        new("Subject", "Facture réglée — merci", "Subject: =?UTF-8?Q?Facture_r=C3=A9gl=C3=A9e_=E2=80=94_merci?="),
    ];

    [Fact]
    public void The_report_holds_everything_with_stable_codes()
    {
        var headers = Forged();
        var report = MessageOrigin.Analyse(headers, "imap.example.org");
        var text = MessageDetailsJson.ToJson(new MessageDetailsSubject("Facture réglée — merci", Sent, Generated, "Shirmail"), report, headers);

        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        Assert.Equal("shirmail.message-details", root.GetProperty("format").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("2026-11-13T19:30:00+01:00", root.GetProperty("generatedAt").GetString());
        Assert.Equal("Facture réglée — merci", root.GetProperty("message").GetProperty("subject").GetString());
        Assert.Equal("2026-11-13T09:00:12+00:00", root.GetProperty("message").GetProperty("date").GetString());

        Assert.Equal("failed", root.GetProperty("verdict").GetProperty("result").GetString());
        Assert.Equal("relay.example", root.GetProperty("verdict").GetProperty("fromDomain").GetString());
        Assert.Equal("mx.example.org", root.GetProperty("verdict").GetProperty("checkedBy").GetString());

        var auth = root.GetProperty("authentication");
        Assert.Equal("fail", auth.GetProperty("dmarc").GetProperty("result").GetString());
        Assert.Equal("p=QUARANTINE", auth.GetProperty("dmarc").GetProperty("comment").GetString());
        Assert.Equal("softFail", auth.GetProperty("spf").GetProperty("result").GetString());
        Assert.True(auth.GetProperty("spf").GetProperty("alignedWithFrom").GetBoolean());
        var dkim = Assert.Single(auth.GetProperty("dkim").EnumerateArray());
        Assert.Equal(("fail", "example.org", "k1", false), (dkim.GetProperty("result").GetString(), dkim.GetProperty("domain").GetString(), dkim.GetProperty("selector").GetString(), dkim.GetProperty("alignedWithFrom").GetBoolean()));
        Assert.False(auth.GetProperty("spf").TryGetProperty("selector", out _));

        Assert.Equal(report.Warnings.Count, root.GetProperty("warnings").GetArrayLength());
        Assert.Contains("displayNameHasOtherAddress", root.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));

        var identity = root.GetProperty("identity");
        Assert.Equal("198.51.100.7", identity.GetProperty("originIp").GetString());
        Assert.Equal(JsonValueKind.Null, identity.GetProperty("replyTo").ValueKind);
        Assert.Equal(32, identity.GetProperty("transitSeconds").GetDouble());

        var route = root.GetProperty("route").EnumerateArray().ToList();
        Assert.Equal(2, route.Count);
        Assert.Equal((1, "192.168.1.20", false, true), (route[0].GetProperty("step").GetInt32(), route[0].GetProperty("fromIp").GetString(), route[0].GetProperty("fromIpIsPublic").GetBoolean(), route[0].GetProperty("encrypted").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, route[0].GetProperty("delaySeconds").ValueKind);
        Assert.Equal(32, route[1].GetProperty("delaySeconds").GetDouble());
        Assert.False(route[1].GetProperty("encrypted").GetBoolean());
        Assert.Contains("\r\n\tby mx.example.org", route[1].GetProperty("raw").GetString(), StringComparison.Ordinal);

        var fields = root.GetProperty("headers").EnumerateArray().ToList();
        Assert.Equal(headers.Count, fields.Count);
        Assert.Equal(headers.Select(h => (h.Name, h.Value, h.Raw)), fields.Select(f => (f.GetProperty("name").GetString()!, f.GetProperty("value").GetString()!, f.GetProperty("raw").GetString()!)));
        Assert.Equal(string.Join("\r\n", headers.Select(h => h.Raw)), root.GetProperty("rawHeaders").GetString());

        // Readable in a text editor: indented, accents not escaped.
        Assert.Contains("\n  \"format\": \"shirmail.message-details\"", text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("Facture réglée — merci", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bare_message_keeps_the_same_shape()
    {
        List<HeaderField> headers = [new("From", "a@b.example", "From: a@b.example")];
        var text = MessageDetailsJson.ToJson(new MessageDetailsSubject(string.Empty, Sent, Generated, "Shirmail"), MessageOrigin.Analyse(headers, "imap.example.org"), headers);

        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        Assert.Equal("unverified", root.GetProperty("verdict").GetProperty("result").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("verdict").GetProperty("checkedBy").ValueKind);
        Assert.Equal("missing", root.GetProperty("authentication").GetProperty("dmarc").GetProperty("result").GetString());
        Assert.Equal(0, root.GetProperty("authentication").GetProperty("dkim").GetArrayLength());
        Assert.Equal(["noAuthenticationResults"], root.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
        Assert.Equal(0, root.GetProperty("route").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("identity").GetProperty("transitSeconds").ValueKind);
    }

    [Fact]
    public async Task The_report_is_written_to_a_stream_as_utf8()
    {
        List<HeaderField> headers = [new("Subject", "Été", "Subject: Été")];
        using var stream = new MemoryStream();
        await MessageDetailsJson.WriteAsync(stream, new MessageDetailsSubject("Été", Sent, Generated, "Shirmail"), MessageOrigin.Analyse(headers, "imap.example.org"), headers, TestContext.Current.CancellationToken);

        var written = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.Equal(MessageDetailsJson.ToJson(new MessageDetailsSubject("Été", Sent, Generated, "Shirmail"), MessageOrigin.Analyse(headers, "imap.example.org"), headers), written);
    }
}

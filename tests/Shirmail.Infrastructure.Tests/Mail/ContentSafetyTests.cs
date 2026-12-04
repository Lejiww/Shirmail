// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

public sealed class ContentSafetyTests
{
    [Fact]
    public void Html_is_reduced_to_text_without_scripts_or_styles()
    {
        const string html = """
            <html><head><title>T</title><style>p{color:red}</style><script>alert('x')</script></head>
            <body><p>Hello&nbsp;<b>Ada</b>,</p><div>Second&amp;line</div><ul><li>One</li><li>Two</li></ul>
            <img src="https://tracker.example/pixel.gif" alt="logo"><noscript>no</noscript></body></html>
            """;
        var text = HtmlTextConverter.Convert(html);

        Assert.DoesNotContain("alert", text, StringComparison.Ordinal);
        Assert.DoesNotContain("color", text, StringComparison.Ordinal);
        Assert.DoesNotContain("tracker", text, StringComparison.Ordinal);
        Assert.Contains("Hello Ada,", text, StringComparison.Ordinal);
        Assert.Contains("Second&line", text, StringComparison.Ordinal);
        Assert.Contains("• One", text, StringComparison.Ordinal);
        Assert.Contains("[logo]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Link_targets_are_shown_next_to_their_label()
    {
        var text = HtmlTextConverter.Convert("""<p><a href="https://evil.example/login">https://bank.example</a> <a href="javascript:steal()">click</a></p>""");
        Assert.Contains("https://bank.example <https://evil.example/login>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("C:\\Windows\\evil.exe", "evil.exe")]
    [InlineData("invoice\u202Efdp.exe", "invoicefdp.exe")]
    [InlineData("   ", "attachment")]
    [InlineData("report.pdf.", "report.pdf")]
    public void Attachment_names_are_sanitized(string input, string expected) =>
        Assert.Equal(expected, MailKitImapSession.SafeFileName(input));
}

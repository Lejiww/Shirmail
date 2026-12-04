// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>Untrusted HTML mail becomes markup that runs nothing and fetches nothing.</summary>
public sealed class HtmlMailSanitizerTests
{
    private static readonly IReadOnlyDictionary<string, string> NoImages = new Dictionary<string, string>();

    private static string Clean(string html) => HtmlMailSanitizer.Sanitize(html, NoImages).Html;

    [Theory]
    [InlineData("<p>Hi</p><script>alert(1)</script>", "script")]
    [InlineData("<p onclick=\"steal()\">Hi</p>", "onclick")]
    [InlineData("<img src=x onerror=\"steal()\">", "onerror")]
    [InlineData("<a href=\"javascript:steal()\">Hi</a>", "javascript:")]
    [InlineData("<a href=\"data:text/html,<script>x</script>\">Hi</a>", "data:text")]
    [InlineData("<iframe src=\"https://evil.example\"></iframe>", "iframe")]
    [InlineData("<object data=\"x.swf\"></object><embed src=\"x\">", "object")]
    [InlineData("<form action=\"https://evil.example\"><input name=p type=password></form>", "form")]
    [InlineData("<form action=\"https://evil.example\"><input name=p type=password></form>", "input")]
    [InlineData("<svg onload=\"steal()\"><circle /></svg>", "onload")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=https://evil.example\">", "refresh")]
    [InlineData("<base href=\"https://evil.example/\"><a href=\"x\">Hi</a>", "<base")]
    [InlineData("<link rel=\"stylesheet\" href=\"https://tracker.example/s.css\">", "tracker")]
    public void Active_content_is_removed(string html, string forbidden)
    {
        Assert.DoesNotContain(forbidden, Clean(html), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A remote address survives only as the inert marker read by <see cref="RemoteImageLoader"/>, never
    /// as something the renderer could fetch (src, srcset, CSS url(), legacy background).
    /// </summary>
    [Fact]
    public void Remote_images_and_css_urls_are_never_fetchable_and_remote_images_are_counted()
    {
        var result = HtmlMailSanitizer.Sanitize(
            """
            <style>body { background: url(https://tracker.example/bg.png); }</style>
            <div style="color: red; background-image: url('https://tracker.example/pixel.gif')">Text</div>
            <img src="https://tracker.example/open.gif?id=42" width="1" height="1">
            <img src="http://tracker.example/b.png">
            <img srcset="https://tracker.example/x2.png 2x">
            <table background="https://tracker.example/table.png"><tr><td background="https://tracker.example/cell.png">x</td></tr></table>
            """,
            NoImages);

        var withoutMarkers = System.Text.RegularExpressions.Regex.Replace(result.Html, "data-shirmail-remote=\"[^\"]*\"", string.Empty);
        Assert.DoesNotContain("tracker.example", withoutMarkers, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("data-shirmail-remote=\"https://tracker.example/open.gif?id=42\"", result.Html, StringComparison.Ordinal);
        Assert.Contains("data-shirmail-remote=\"http://tracker.example/b.png\"", result.Html, StringComparison.Ordinal);
        Assert.Contains("color: #FF0000", result.Html, StringComparison.Ordinal);
        Assert.Contains("Text", result.Html, StringComparison.Ordinal);
        Assert.Equal(2, result.BlockedRemoteImages);
    }

    [Fact]
    public void Inline_images_become_data_uris_and_unknown_ones_are_dropped()
    {
        var images = new Dictionary<string, string> { [HtmlMailSanitizer.NormalizeContentId("<Logo@Example>")] = "data:image/png;base64,AAAA" };

        var html = HtmlMailSanitizer.Sanitize("""<img src="cid:logo@example" alt="Logo"><img src="cid:missing" alt="Missing">""", images).Html;

        Assert.Contains("src=\"data:image/png;base64,AAAA\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("cid:", html, StringComparison.Ordinal);
        Assert.EndsWith(">Missing", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Formatting_and_safe_links_are_kept_without_new_windows()
    {
        var html = Clean("""<h1>Title</h1><p><b>Bold</b> <a href="https://shop.example/x" target="_blank">Shop</a> <a href="mailto:a@b.example">Mail</a></p><table><tr><td style="padding: 8px">Cell</td></tr></table>""");

        Assert.Contains("<h1>Title</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<b>Bold</b>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://shop.example/x\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"mailto:a@b.example\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("target", html, StringComparison.Ordinal);
        Assert.Contains("padding: 8px", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Colours_are_written_in_hex_because_the_renderer_draws_nothing_for_rgba()
    {
        var html = Clean("""<p style="color: rgb(44, 44, 44); background-color: rgba(0, 0, 0, 0)">Text</p><div style="border-left: 1px solid #E8EAED">x</div>""");

        Assert.DoesNotContain("rgb", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("color: #2C2C2C", html, StringComparison.Ordinal);
        Assert.Contains("background-color: transparent", html, StringComparison.Ordinal);
        Assert.Contains("#E8EAED", html, StringComparison.Ordinal);
        Assert.Equal("a: #0A141E; b: transparent", HtmlMailSanitizer.ToHexColors("a: rgba(10,20,30,0.5); b: rgba(1, 2, 3, 0)"));
    }

    [Fact]
    public async Task Blocked_images_leave_their_alternative_text_instead_of_an_empty_frame()
    {
        var result = HtmlMailSanitizer.Sanitize("""<p><img src="https://tracker.example/logo.png" alt="Google" width="74" height="24"> Account</p><img src="https://tracker.example/spacer.gif" width="600" height="400"><img src="cid:missing" alt="Missing part">""", NoImages);
        Assert.Equal(2, result.BlockedRemoteImages);

        var shown = await new RemoteImageLoader(new NoNetwork()).PrepareAsync(result.Html, "reader@example.net", Application.Mail.RemoteImagePolicy.None, CancellationToken.None);
        Assert.DoesNotContain("<img", shown.Html, StringComparison.Ordinal);
        Assert.Contains("Google Account", shown.Html, StringComparison.Ordinal);
        Assert.Contains("Missing part", shown.Html, StringComparison.Ordinal);
    }

    private sealed class NoNetwork : IRemoteImageFetcher
    {
        public Task<string?> FetchAsync(Uri address, CancellationToken cancellationToken) => throw new InvalidOperationException("No request expected.");
    }

    /// <summary>Google's real button (October 2026 account message), as received.</summary>
    internal const string GoogleButton = """
        <table width="100%" border="0" cellpadding="0" cellspacing="0"><tbody><tr><td style="padding-bottom: 16px; padding-top: 16px; text-align: center"><div align="center"><a href="https://c.gle/x" style="background-color: #0B57D0; border: 0 solid transparent; border-radius: 60px; color: #FFFFFF; display: inline-block; font-family: 'Google Sans', Roboto, arial, sans-serif; font-size: 16px; font-weight: 500; padding-bottom: 12px; padding-top: 12px; text-align: center; text-decoration: none; width: auto; word-break: keep-all"><span style="word-break: break-word; padding-left: 32px; padding-right: 32px; font-size: 16px; display: inline-block; letter-spacing: normal"><span style="word-break: break-word; line-height: 24px">Accéder à votre compte Google</span></span></a></div></td></tr></tbody></table>
        """;

    [Fact]
    public void Newsletter_buttons_become_table_cell_buttons_the_renderer_lays_out_correctly()
    {
        var html = Clean(GoogleButton);

        Assert.Contains("<table align=\"center\" border=\"0\" cellpadding=\"0\" cellspacing=\"0\"><tr><td style=\"background-color: #0B57D0; padding: 12px 32px 12px 32px; text-align: center\"><a href=\"https://c.gle/x\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("inline-block", html, StringComparison.Ordinal);
        Assert.DoesNotContain("transparent", html, StringComparison.Ordinal);
        Assert.Contains("Accéder à votre compte Google</span></span></a></td></tr></table>", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("border: 0 solid transparent; color: red", " color: red")]
    [InlineData("border-top: 1px solid transparent; padding: 2px", " padding: 2px")]
    [InlineData("border: none; border-left: 1px solid #E8EAED", " border-left: 1px solid #E8EAED")]
    [InlineData("border-radius: 4px; border-collapse: collapse", "border-radius: 4px; border-collapse: collapse")]
    public void Invisible_borders_are_dropped_because_the_renderer_draws_them_black(string style, string expected)
    {
        Assert.Equal(expected, HtmlMailSanitizer.RemoveInvisibleBorders(style));
    }

    [Theory]
    [InlineData("<style>@import url(https://tracker.example/a.css); p { color: red }</style>", "tracker.example")]
    [InlineData("<style>@font-face { font-family: X; src: url(https://tracker.example/f.woff) } p { color: red }</style>", "tracker.example")]
    [InlineData("<style>p { background: url(https://tracker.example/bg.png) }</style>", "tracker.example")]
    [InlineData("<style>p { position: fixed; top: 0 }</style>", "position")]
    [InlineData("<style>a { border: 0 solid transparent; color: red }</style>", "transparent")]
    public void Style_sheets_keep_plain_rules_only(string html, string forbidden)
    {
        Assert.DoesNotContain(forbidden, Clean(html), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Oversized_html_is_cut_before_parsing()
    {
        var huge = "<p>" + new string('a', HtmlMailSanitizer.MaxHtmlChars + 1000) + "</p>";
        Assert.True(Clean(huge).Length <= HtmlMailSanitizer.MaxHtmlChars + 16);
    }
}

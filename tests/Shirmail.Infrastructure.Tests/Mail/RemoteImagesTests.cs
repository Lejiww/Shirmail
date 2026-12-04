// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>Tracking pixels are found before any request; remote images load only when allowed, safely.</summary>
public sealed class RemoteImagesTests
{
    private const string Reader = "helene.test@example.net";
    private const string Png = "data:image/png;base64,iVBORw0KGgo=";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static TrackerSignal? Detect(string imageHtml, string? url = null)
    {
        var document = new HtmlParser().ParseDocument("<!doctype html><html><body>" + imageHtml);
        // The first image is the one judged; the others give their address in data-url.
        var images = document.QuerySelectorAll("img")
            .Select((img, i) => (Image: img, Address: new Uri(i == 0 ? url ?? "https://cdn.shop.example/banner.png" : img.GetAttribute("data-url")!)))
            .ToList();
        return TrackingPixelDetector.Detect(images[0].Image, images[0].Address, Reader, TrackingPixelDetector.VisibleAddresses(images));
    }

    [Theory]
    [InlineData("""<img width="1" height="1">""")]
    [InlineData("""<img width="0" height="0">""")]
    [InlineData("""<img width="600" height="1">""")]
    [InlineData("""<img style="width: 1px; height: 1px">""")]
    [InlineData("""<img style="max-height: 0px">""")]
    [InlineData("""<img width="2px" height="2px">""")]
    public void Images_too_small_to_show_anything_are_trackers(string html)
    {
        Assert.Equal(TrackerSignal.Invisible, Detect(html));
    }

    [Theory]
    [InlineData("""<img style="display: none" width="100" height="40">""")]
    [InlineData("""<img style="visibility: hidden">""")]
    [InlineData("""<img style="opacity: 0">""")]
    [InlineData("""<div style="display: none"><table><tr><td><img width="300"></td></tr></table></div>""")]
    [InlineData("""<div style="max-height: 0px; overflow: hidden"><img width="300" height="200"></div>""")]
    [InlineData("""<div hidden><img></div>""")]
    public void Hidden_images_are_trackers(string html)
    {
        Assert.Equal(TrackerSignal.Hidden, Detect(html));
    }

    /// <summary>Found in a real Google message: the mobile version of the layout, hidden by default.</summary>
    [Theory]
    [InlineData("""<table style="display: none; max-height: 0; overflow: hidden"><tr><td><img height="24"> You received this e-mail because of your account.</td></tr></table>""")]
    [InlineData("""<table style="display: none; max-height: 0; overflow: hidden"><tr><td><img height="24"><img data-url="https://cdn.shop.example/other.png" height="24"></td></tr></table>""")]
    [InlineData("""<div style="display: none"><img width="300" alt="Mobile banner"></div>""")]
    [InlineData("""<img style="display: none" alt="Mobile banner">""")]
    public void Hidden_parts_of_a_layout_are_not_trackers(string html)
    {
        Assert.Null(Detect(html));
    }

    [Fact]
    public void A_hidden_copy_of_a_displayed_image_is_not_a_tracker()
    {
        Assert.Null(Detect("""<div style="display: none"><img width="24"></div><img data-url="https://cdn.shop.example/banner.png" width="24">"""));
        Assert.Equal(TrackerSignal.Hidden, Detect("""<div style="display: none"><img width="24"></div><img data-url="https://cdn.shop.example/elsewhere.png" width="24">"""));
    }

    [Theory]
    [InlineData("https://mailtrack.io/trace/mail/abc.png")]
    [InlineData("https://abc.mailtrack.io/x")]
    [InlineData("https://shop.us5.list-manage.com/track/open.php?u=1&id=2&e=3")]
    [InlineData("https://u123.ct.sendgrid.net/wf/open?upn=abc")]
    [InlineData("https://mandrillapp.com/track/open.php?u=9")]
    [InlineData("https://r.sp1-brevo.net/tr/op/xyz")]
    [InlineData("https://x.r.mjt.lu/oo/BAAAAABCDEFGHIJKLMNOPQRSTU/abc")]
    [InlineData("https://email.shop.example/o/eJwFwcEJgCAMAMBZXKAfmn1XXZQ")]
    [InlineData("https://abc.awstrack.me/I0/0102/xyz")]
    [InlineData("https://www.google-analytics.com/collect?v=1&tid=UA-1")]
    [InlineData("https://www.facebook.com/tr?id=1&ev=PageView")]
    [InlineData("https://news.shop.example/pixel.gif?id=42")]
    [InlineData("https://news.shop.example/open/42")]
    [InlineData("https://news.shop.example/e/beacon.png")]
    [InlineData("https://r20.rs6.net/on.jsp?a=1")]
    public void Known_tracking_services_and_open_endpoints_are_trackers(string url)
    {
        Assert.Equal(TrackerSignal.KnownTracker, Detect("""<img width="600" height="200" alt="Banner">""", url));
    }

    [Theory]
    [InlineData("https://img.shop.example/p.png?r=helene.test@example.net")]
    [InlineData("https://img.shop.example/p.png?r=helene.test%40example.net")]
    [InlineData("https://img.shop.example/p.png?r=HELENE.TEST@EXAMPLE.NET")]
    [InlineData("https://img.shop.example/p/aGVsZW5lLnRlc3RAZXhhbXBsZS5uZXQ/logo.png")]
    [InlineData("https://img.shop.example/p.png?h=342869220e0d768b9cafaedffe4db350")] // MD5
    [InlineData("https://img.shop.example/p.png?h=F7DC4AAE792E7A97321DBDE5F5B323D32971E482A04FB07C34C29EF8BF78EAD2")] // SHA-256
    public void Addresses_carrying_the_reader_identity_are_trackers(string url)
    {
        Assert.Equal(TrackerSignal.PersonalAddress, Detect("""<img width="600" height="200">""", url));
    }

    [Theory]
    [InlineData("https://img.shop.example/p.png?r=am8rbmV3c0BleGFtcGxlLm5ldA")]
    [InlineData("https://img.shop.example/p.png?r=am8rbmV3c0BleGFtcGxlLm5ldA%3D%3D")]
    [InlineData("https://img.shop.example/p/am8rbmV3c0BleGFtcGxlLm5ldA/x.png")]
    [InlineData("https://img.shop.example/p.png?r=jo%2Bnews%40example.net")]
    public void Base64_with_plus_or_slash_still_reveals_the_reader(string url)
    {
        // Base64 of "jo+news@example.net" contains a "+".
        Assert.True(TrackingPixelDetector.CarriesAddress(url, "jo+news@example.net"));
        Assert.False(TrackingPixelDetector.CarriesAddress(url, "someone.else@example.net"));
    }

    [Theory]
    [InlineData("https://cdn.shop.example/banner.png", """<img width="600" height="200" alt="Sale">""")]
    [InlineData("https://cdn.shop.example/products/open-air-tent.jpg", """<img width="300">""")]
    [InlineData("https://i.scdn.co/image/ab67616d0000b273", """<img style="width: 100%">""")]
    [InlineData("https://music.example/track/123/cover.jpg", """<img width="120" height="120">""")]
    [InlineData("https://cdn.shop.example/logo.png", """<img>""")]
    [InlineData("https://cdn.shop.example/o/logo.png", """<img width="80" height="40">""")]
    public void Ordinary_images_are_not_trackers(string url, string html)
    {
        Assert.Null(Detect(html, url));
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.0.0.8", false)]
    [InlineData("172.16.4.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd12:3456::1", false)]
    [InlineData("::ffff:192.168.1.1", false)]
    [InlineData("64:ff9b::a00:1", false)]
    [InlineData("2002:c0a8:101::1", false)]
    [InlineData("93.184.216.34", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946", true)]
    [InlineData("::ffff:93.184.216.34", true)]
    public void Only_public_internet_addresses_may_be_contacted(string address, bool allowed)
    {
        Assert.Equal(allowed, HttpRemoteImageFetcher.IsPublic(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0 }, "image/png")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, "image/gif")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4, 0x57, 0x45, 0x42, 0x50 }, "image/webp")]
    [InlineData(new byte[] { 0x3C, 0x73, 0x76, 0x67 }, null)]
    [InlineData(new byte[] { 0x3C, 0x68, 0x74, 0x6D, 0x6C }, null)]
    [InlineData(new byte[] { }, null)]
    public void Images_are_recognized_from_their_content_never_from_the_server_claim(byte[] data, string? expected)
    {
        Assert.Equal(expected, HttpRemoteImageFetcher.ImageType(data));
    }

    private const string Stored = """
        <p>Hello<img data-shirmail-remote="https://cdn.shop.example/a.png" alt="Product A" width="200" height="100"></p>
        <p><img data-shirmail-remote="https://cdn.shop.example/b.png" width="200"><img data-shirmail-remote="https://shop.example/track/open?id=1" width="1" height="1" alt="x"></p>
        """;

    private sealed class FakeFetcher(Func<Uri, string?>? answer = null) : IRemoteImageFetcher
    {
        public List<Uri> Requested { get; } = [];

        public Task<string?> FetchAsync(Uri address, CancellationToken cancellationToken)
        {
            lock (Requested)
            {
                Requested.Add(address);
            }

            return Task.FromResult(answer is null ? Png : answer(address));
        }
    }

    [Fact]
    public async Task Without_consent_nothing_is_requested_and_no_remote_address_remains()
    {
        var fetcher = new FakeFetcher();
        var result = await new RemoteImageLoader(fetcher).PrepareAsync(Stored, Reader, RemoteImagePolicy.None, Ct);

        Assert.Empty(fetcher.Requested);
        Assert.Equal(new PreparedHtml(result.Html, 2, 1, 1, 0) { TrackerDetails = result.TrackerDetails }, result);
        Assert.DoesNotContain("shop.example", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", result.Html, StringComparison.Ordinal);
        Assert.Contains("HelloProduct A", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain(">x<", result.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Allowed_images_are_inlined_and_trackers_stay_out()
    {
        var fetcher = new FakeFetcher();
        var result = await new RemoteImageLoader(fetcher).PrepareAsync(Stored, Reader, new RemoteImagePolicy(true, false), Ct);

        Assert.Equal(["https://cdn.shop.example/a.png", "https://cdn.shop.example/b.png"], fetcher.Requested.Select(u => u.AbsoluteUri).Order());
        Assert.Equal(new PreparedHtml(result.Html, 0, 1, 1, 0) { TrackerDetails = result.TrackerDetails }, result);
        Assert.Equal(2, result.Html.Split(Png).Length - 1);
        Assert.DoesNotContain("shop.example", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-shirmail", result.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Trackers_load_only_when_the_policy_says_so_and_failures_leave_the_text()
    {
        var fetcher = new FakeFetcher(u => u.Host == "shop.example" ? Png : null);
        var result = await new RemoteImageLoader(fetcher).PrepareAsync(Stored, Reader, new RemoteImagePolicy(true, true), Ct);

        Assert.Equal(3, fetcher.Requested.Count);
        Assert.Equal(new PreparedHtml(result.Html, 0, 1, 0, 2) { TrackerDetails = result.TrackerDetails }, result);
        Assert.Contains("HelloProduct A", result.Html, StringComparison.Ordinal);
        Assert.Single(result.Html.Split(Png).Skip(1));
    }

    [Fact]
    public async Task Each_tracker_is_described_without_any_request()
    {
        var fetcher = new FakeFetcher();
        var result = await new RemoteImageLoader(fetcher).PrepareAsync(Stored, Reader, new RemoteImagePolicy(true, false), Ct);

        var tracker = Assert.Single(result.TrackerDetails);
        Assert.Equal("https://shop.example/track/open?id=1", tracker.Address.OriginalString);
        Assert.Equal(TrackerReasons.Invisible | TrackerReasons.TrackingAddress, tracker.Reasons);
        Assert.Null(tracker.Service);
        Assert.Equal("1 × 1", tracker.DeclaredSize);
        Assert.True(tracker.Blocked);
        Assert.DoesNotContain(fetcher.Requested, u => u.Host == "shop.example");

        var loaded = await new RemoteImageLoader(fetcher).PrepareAsync(Stored, Reader, new RemoteImagePolicy(true, true), Ct);
        Assert.False(Assert.Single(loaded.TrackerDetails).Blocked);
    }

    [Fact]
    public async Task A_tracker_gives_every_reason_and_its_service()
    {
        var stored = """
            <p><img data-shirmail-remote="https://abc.mailtrack.io/trace/aGVsZW5lLnRlc3RAZXhhbXBsZS5uZXQ.png?h=342869220e0d768b9cafaedffe4db350" style="display: none"></p>
            <p><img data-shirmail-remote="https://www.facebook.com/tr?id=1&amp;r=helene.test%40example.net" width="300" height="20"></p>
            <p><img data-shirmail-remote="https://cdn.shop.example/logo.png" width="80" height="40" alt="Shop"></p>
            """;
        var result = await new RemoteImageLoader(new FakeFetcher()).PrepareAsync(stored, Reader, RemoteImagePolicy.None, Ct);

        Assert.Equal(2, result.Trackers);
        Assert.Collection(
            result.TrackerDetails,
            first =>
            {
                Assert.Equal("Mailtrack", first.Service);
                Assert.Equal(TrackerReasons.Hidden | TrackerReasons.KnownService | TrackerReasons.EncodedReaderAddress | TrackerReasons.HashedReaderAddress, first.Reasons);
                Assert.Null(first.DeclaredSize);
            },
            second =>
            {
                Assert.Equal("Meta", second.Service);
                Assert.Equal(TrackerReasons.KnownService | TrackerReasons.ReaderAddress, second.Reasons);
                Assert.Equal("300 × 20", second.DeclaredSize);
            });
        Assert.All(result.TrackerDetails, t => Assert.True(t.Blocked));
    }

    [Fact]
    public async Task Trackers_can_be_marked_where_they_stand_even_inside_hidden_content()
    {
        var stored = """
            <p>Before<img data-shirmail-remote="https://shop.example/track/open?id=1" width="1" height="1"></p>
            <div style="display: none"><div><img data-shirmail-remote="https://abc.mailtrack.io/x"></div></div>
            <p>After</p>
            """;
        var fetcher = new FakeFetcher();
        var marked = await new RemoteImageLoader(fetcher).PrepareAsync(stored, Reader, RemoteImagePolicy.None with { TrackerMark = "Pixel <b>" }, Ct);

        Assert.Empty(fetcher.Requested);
        Assert.Contains(">Pixel &lt;b&gt; 1</span></p>", marked.Html, StringComparison.Ordinal);
        Assert.Contains(">Pixel &lt;b&gt; 2</span>", marked.Html, StringComparison.Ordinal);
        Assert.True(marked.Html.IndexOf("Pixel &lt;b&gt; 2", StringComparison.Ordinal) < marked.Html.IndexOf("After", StringComparison.Ordinal));
        Assert.DoesNotContain("example", marked.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("mailtrack", marked.Html, StringComparison.Ordinal);

        var plain = await new RemoteImageLoader(fetcher).PrepareAsync(stored, Reader, RemoteImagePolicy.None, Ct);
        Assert.DoesNotContain("Pixel", plain.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_forged_marker_cannot_bring_a_script_or_a_local_file()
    {
        var fetcher = new FakeFetcher();
        var html = """<img data-shirmail-remote="javascript:alert(1)" alt="a"><img data-shirmail-remote="file:///etc/passwd" alt="b"><a data-shirmail-remote="https://x.example/c.png">c</a>""";
        var result = await new RemoteImageLoader(fetcher).PrepareAsync(html, Reader, new RemoteImagePolicy(true, true), Ct);

        Assert.Empty(fetcher.Requested);
        Assert.DoesNotContain("javascript", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("file:", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("x.example", result.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Styles_and_layout_survive_the_preparation()
    {
        const string stored = """<style>p { color: #0B57D0 }</style><table width="100%"><tbody><tr><td style="padding: 8px">Hello<img data-shirmail-remote="https://cdn.shop.example/a.png" alt="Logo"></td></tr></tbody></table><p>End</p>""";

        var result = await new RemoteImageLoader(new FakeFetcher()).PrepareAsync(stored, Reader, RemoteImagePolicy.None, Ct);

        Assert.Equal("""<style>p { color: #0B57D0 }</style><table width="100%"><tbody><tr><td style="padding: 8px">HelloLogo</td></tr></tbody></table><p>End</p>""", result.Html);
    }

    [Fact]
    public void A_marker_written_by_the_sender_is_removed_at_reception()
    {
        var stored = HtmlMailSanitizer.Sanitize(
            """<img src="cid:logo" data-shirmail-remote="http://192.168.1.1/reboot" alt="a"><p data-shirmail-remote="https://evil.example/x.png">b</p>""",
            new Dictionary<string, string> { ["logo"] = Png }).Html;

        Assert.DoesNotContain("evil.example", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("192.168", stored, StringComparison.Ordinal);
        Assert.Contains($"src=\"{Png}\"", stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hidden_alternate_images_are_neither_requested_nor_reported()
    {
        const string stored = """
            <img data-shirmail-remote="https://cdn.shop.example/info.png" height="24" alt="">
            <table style="display: none; max-height: 0; overflow: hidden"><tr><td><img data-shirmail-remote="https://cdn.shop.example/info.png" height="24"> Mobile text</td></tr></table>
            """;
        var fetcher = new FakeFetcher();

        var result = await new RemoteImageLoader(fetcher).PrepareAsync(stored, Reader, new RemoteImagePolicy(true, false), Ct);

        Assert.Equal("https://cdn.shop.example/info.png", Assert.Single(fetcher.Requested).AbsoluteUri);
        Assert.Equal(new PreparedHtml(result.Html, 0, 0, 0, 0), result);
        Assert.Single(result.Html.Split(Png).Skip(1));
    }

    /// <summary>The real Google message: its mobile copy sits in a table hidden inline, which the renderer draws.</summary>
    [Fact]
    public async Task Content_hidden_inline_is_removed_so_newsletters_do_not_show_twice()
    {
        const string stored = """
            <table width="100%"><tbody><tr><td><p>You received this e-mail (desktop)</p></td></tr></tbody></table>
            <table align="center" width="100%" style="display: none; max-height: 0; overflow: hidden"><tbody><tr><td><p>You received this e-mail (mobile)</p></td></tr></tbody></table>
            <div style="max-height: 0px; overflow: hidden">Preview text shown in the inbox list</div>
            <span hidden>hidden</span><p style="visibility: hidden">invisible</p><p>End</p>
            """;

        var result = await new RemoteImageLoader(new FakeFetcher()).PrepareAsync(stored, Reader, RemoteImagePolicy.None, Ct);

        Assert.Contains("(desktop)", result.Html, StringComparison.Ordinal);
        Assert.Contains("End", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("(mobile)", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("Preview text", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("invisible", result.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Content_hidden_by_a_class_of_the_style_sheet_is_removed()
    {
        var stored = HtmlMailSanitizer.Sanitize(
            """
            <style>.mobile, td.m-only { display: none !important; } .title { color: rgba(11, 87, 208, 1); } @media (max-width: 600px) { .mobile { display: block !important; } .desktop { display: none; } }</style>
            <div class="desktop"><p class="title">Desktop layout</p></div><div class="mobile">Mobile layout</div>
            <table><tr><td class="m-only">Mobile cell</td><td>Cell</td></tr></table>
            """,
            new Dictionary<string, string>()).Html;

        Assert.Contains("class=\"title\"", stored, StringComparison.Ordinal);
        Assert.Contains("#0B57D0", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("@media", stored, StringComparison.Ordinal);

        var result = await new RemoteImageLoader(new FakeFetcher()).PrepareAsync(stored, Reader, RemoteImagePolicy.None, Ct);

        Assert.Contains("Desktop layout", result.Html, StringComparison.Ordinal);
        Assert.Contains(">Cell<", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("Mobile layout", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("Mobile cell", result.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lone_tracker_hidden_by_a_class_is_still_detected()
    {
        var stored = HtmlMailSanitizer.Sanitize(
            """<style>.px { display: none; }</style><p>Hi</p><img class="px" src="https://news.shop.example/r/8f3a2c1d">""",
            new Dictionary<string, string>()).Html;
        var fetcher = new FakeFetcher();

        var result = await new RemoteImageLoader(fetcher).PrepareAsync(stored, Reader, new RemoteImagePolicy(true, false), Ct);

        Assert.Empty(fetcher.Requested);
        Assert.Equal(1, result.BlockedTrackers);
    }

    [Fact]
    public async Task Html_without_remote_images_is_returned_unchanged()
    {
        var html = "<p>Plain <b>text</b></p>";
        var result = await new RemoteImageLoader(new FakeFetcher()).PrepareAsync(html, Reader, new RemoteImagePolicy(true, true), Ct);
        Assert.Same(html, result.Html);
    }

    [Fact]
    public async Task The_sanitizer_output_feeds_the_loader_end_to_end()
    {
        var stored = HtmlMailSanitizer.Sanitize(
            """<p>Hi</p><img src="https://cdn.shop.example/a.png" alt="A" width="300"><img src="https://shop.example/o.gif?u=1" width="1" height="1">""",
            new Dictionary<string, string>());
        Assert.Equal(2, stored.BlockedRemoteImages);
        Assert.DoesNotContain("src=\"http", stored.Html, StringComparison.Ordinal);
        Assert.Contains("data-shirmail-remote=\"https://cdn.shop.example/a.png\"", stored.Html, StringComparison.Ordinal);

        var fetcher = new FakeFetcher();
        var result = await new RemoteImageLoader(fetcher).PrepareAsync(stored.Html, Reader, new RemoteImagePolicy(true, false), Ct);
        Assert.Equal("https://cdn.shop.example/a.png", Assert.Single(fetcher.Requested).AbsoluteUri);
        Assert.Equal(1, result.BlockedTrackers);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(respond(request));
        }
    }

    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    [Fact]
    public async Task Fetcher_returns_a_data_uri_sends_no_referrer_and_caches_the_result()
    {
        HttpRequestMessage? seen = null;
        using var handler = new StubHandler(r =>
        {
            seen = r;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PngBytes) };
        });
        using var fetcher = new HttpRemoteImageFetcher(handler, NullLogger.Instance);
        var address = new Uri("https://cdn.shop.example/a.png");

        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(PngBytes), await fetcher.FetchAsync(address, Ct));
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(PngBytes), await fetcher.FetchAsync(address, Ct));
        Assert.Equal(1, handler.Calls);
        Assert.Null(seen!.Headers.Referrer);
        Assert.False(seen.Headers.Contains("Cookie"));
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("404")]
    [InlineData("large")]
    [InlineData("scheme")]
    public async Task Fetcher_refuses_what_is_not_a_safe_image(string kind)
    {
        using var handler = new StubHandler(_ => kind switch
        {
            "svg" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<svg onload=\"x()\"/>", System.Text.Encoding.UTF8, "image/png") },
            "404" => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([.. PngBytes, .. new byte[HttpRemoteImageFetcher.MaxImageBytes]]) },
        });
        using var fetcher = new HttpRemoteImageFetcher(handler, NullLogger.Instance);

        var address = new Uri(kind == "scheme" ? "ftp://cdn.shop.example/a.png" : "https://cdn.shop.example/a.png");
        Assert.Null(await fetcher.FetchAsync(address, Ct));
    }

    [Fact]
    public async Task Fetcher_never_connects_to_the_local_network()
    {
        using var fetcher = new HttpRemoteImageFetcher(NullLogger<HttpRemoteImageFetcher>.Instance);
        Assert.Null(await fetcher.FetchAsync(new Uri("http://127.0.0.1:9/router.png"), Ct));
        Assert.Null(await fetcher.FetchAsync(new Uri("http://localhost:9/x.png"), Ct));
        Assert.Null(await fetcher.FetchAsync(new Uri("http://192.168.1.1/x.png"), Ct));
    }
}

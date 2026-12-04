// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Platform;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>Pictures of the accounts on the network and on disk.</summary>
public sealed class AccountPictureSourceTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 1, 2, 3];

    [Fact]
    public void The_largest_touch_icon_comes_first_and_svg_or_plain_http_icons_are_left_out()
    {
        const string html = """
            <html><head>
            <link rel="icon" href="/favicon-32.png" sizes="32x32">
            <link rel='shortcut icon' href='https://cdn.example.org/fav.ico'>
            <link rel="icon" type="image/svg+xml" href="/logo.svg">
            <link rel="mask-icon" href="/mask.png">
            <link href="/touch.png" rel="apple-touch-icon" sizes="180x180" />
            <link rel="icon" href="http://insecure.example.org/i.png" sizes="192x192">
            <link rel="stylesheet" href="/site.css">
            </head></html>
            """;
        var links = HttpAccountPictureSource.IconLinks(html, new Uri("https://www.example.org/home"));
        Assert.Equal(
            ["https://www.example.org/touch.png", "https://www.example.org/favicon-32.png", "https://cdn.example.org/fav.ico"],
            links.Select(l => l.AbsoluteUri));
    }

    [Fact]
    public void The_Google_picture_is_taken_only_from_googleusercontent_and_asked_larger()
    {
        Assert.Equal(
            "https://lh3.googleusercontent.com/a/abc=s256-c",
            HttpAccountPictureSource.GooglePicture("""{"sub":"1","picture":"https://lh3.googleusercontent.com/a/abc=s96-c"}""")!.AbsoluteUri);
        Assert.Null(HttpAccountPictureSource.GooglePicture("""{"picture":"https://evil.example.org/a.png"}"""));
        Assert.Null(HttpAccountPictureSource.GooglePicture("""{"picture":"http://lh3.googleusercontent.com/a"}"""));
        Assert.Null(HttpAccountPictureSource.GooglePicture("not json"));
    }

    [Fact]
    public void Gravatar_receives_only_the_fingerprint_of_the_address()
    {
        var uri = HttpAccountPictureSource.GravatarUri("  Ada@Example.org ");
        Assert.Equal(HttpAccountPictureSource.GravatarUri("ada@example.org"), uri);
        Assert.DoesNotContain("ada", uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("https", uri.Scheme);
        Assert.Contains("d=404", uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_icon_of_a_domain_comes_from_its_home_page_then_its_favicon()
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = new ScriptedHandler(request => request.RequestUri!.AbsoluteUri switch
        {
            "https://example.org/" => Html("""<link rel="icon" href="/missing.png"><link rel="icon" href="/icon.svg">"""),
            "https://example.org/favicon.ico" => Image(Png),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        using var source = new HttpAccountPictureSource(handler, NullLogger<HttpAccountPictureSource>.Instance);

        Assert.Equal(Png, await source.FetchDomainIconAsync("example.org", ct));
        Assert.Equal(["https://example.org/", "https://example.org/missing.png", "https://example.org/favicon.ico"], handler.Requested);
        Assert.Null(await source.FetchDomainIconAsync("../etc", ct));
    }

    [Fact]
    public async Task A_page_that_is_not_an_image_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = new ScriptedHandler(request => request.RequestUri!.AbsolutePath == "/" ? Html("<p>hello</p>") : Html("<p>not an image</p>"));
        using var source = new HttpAccountPictureSource(handler, NullLogger<HttpAccountPictureSource>.Instance);
        Assert.Null(await source.FetchDomainIconAsync("example.org", ct));
        Assert.Null(await source.FetchProviderPhotoAsync(OAuthProvider.Microsoft, "token", ct));
        Assert.Equal("Bearer", handler.Authorizations.Last()?.Scheme);
    }

    [Fact]
    public async Task Pictures_are_files_whose_names_cannot_leave_their_folder()
    {
        var ct = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "shirmail-pictures-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileAccountPictureStore(directory);
            Assert.Null(await store.ReadAsync("domain-example.org", ct));
            await store.WriteAsync("domain-../../example.org", Png, ct);
            Assert.Single(Directory.GetFiles(directory));
            Assert.Equal(Png, (await store.ReadAsync("domain-../../example.org", ct))!.Image);
            await store.DeleteAsync("domain-../../example.org", ct);
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html, System.Text.Encoding.UTF8, "text/html") };

    private static HttpResponseMessage Image(byte[] image) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(image) };

    private sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];

        public List<System.Net.Http.Headers.AuthenticationHeaderValue?> Authorizations { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!.AbsoluteUri);
            Authorizations.Add(request.Headers.Authorization);
            var response = answer(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}

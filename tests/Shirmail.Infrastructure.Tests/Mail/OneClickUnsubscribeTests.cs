// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>RFC 8058 request: a POST with List-Unsubscribe=One-Click, redirects followed only to HTTPS.</summary>
public sealed class OneClickUnsubscribeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Scripted(params Func<HttpRequestMessage, HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Url, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
            return answers[Math.Min(Requests.Count - 1, answers.Length - 1)](request);
        }
    }

    [Fact]
    public async Task The_request_is_a_post_of_the_one_click_form()
    {
        var handler = new Scripted(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpOneClickUnsubscriber(handler);
        Assert.True(await client.PostAsync(new Uri("https://news.test/u/42"), Ct));
        var (method, url, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("https://news.test/u/42", url.ToString());
        Assert.Equal("List-Unsubscribe=One-Click", body);
    }

    [Fact]
    public async Task Redirects_are_followed_to_https_only_and_failures_are_reported()
    {
        var toHttps = new Scripted(
            _ => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://other.test/done") } },
            _ => new HttpResponseMessage(HttpStatusCode.OK));
        using (var client = new HttpOneClickUnsubscriber(toHttps))
        {
            Assert.True(await client.PostAsync(new Uri("https://news.test/u"), Ct));
            Assert.Equal(2, toHttps.Requests.Count);
        }

        var toHttp = new Scripted(_ => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("http://plain.test/") } });
        using (var client = new HttpOneClickUnsubscriber(toHttp))
        {
            Assert.False(await client.PostAsync(new Uri("https://news.test/u"), Ct));
            Assert.Single(toHttp.Requests);
        }

        using (var client = new HttpOneClickUnsubscriber(new Scripted(_ => new HttpResponseMessage(HttpStatusCode.NotFound))))
        {
            Assert.False(await client.PostAsync(new Uri("https://news.test/u"), Ct));
        }

        using (var client = new HttpOneClickUnsubscriber(new Scripted(_ => throw new HttpRequestException("offline"))))
        {
            Assert.False(await client.PostAsync(new Uri("https://news.test/u"), Ct));
        }
    }
}

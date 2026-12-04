// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Platform.OAuth;

namespace Shirmail.Infrastructure.Tests.Platform;

/// <summary>Revocation of a removed account's authorization (RFC 7009), Google only.</summary>
public sealed class OAuthRevocationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OAuthHttpClient Create(HttpMessageHandler handler) => new(
        new Dictionary<OAuthProvider, OAuthClientRegistration>
        {
            [OAuthProvider.Google] = new("client-123", "not-so-secret"),
            [OAuthProvider.Microsoft] = new("client-456", null),
        },
        OAuthProviderDefinition.For,
        new HttpClient(handler),
        new NoBrowser(),
        TimeProvider.System,
        NullLogger<OAuthHttpClient>.Instance);

    [Theory]
    [InlineData(HttpStatusCode.OK, null, true)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_token","error_description":"Token expired or revoked"}""", true)] // already revoked or expired
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_request"}""", false)]
    [InlineData(HttpStatusCode.BadRequest, "<html>bad request</html>", false)]
    [InlineData(HttpStatusCode.BadRequest, null, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, false)]
    public async Task Google_receives_the_refresh_token_on_its_revocation_endpoint(HttpStatusCode status, string? body, bool expected)
    {
        var endpoint = new RecordingEndpoint(status) { Body = body };

        Assert.Equal(expected, await Create(endpoint).RevokeAsync(OAuthProvider.Google, "refresh/1+x", Ct));

        var (uri, form) = Assert.Single(endpoint.Requests);
        Assert.Equal("https://oauth2.googleapis.com/revoke", uri.AbsoluteUri);
        Assert.Equal("token=refresh%2F1%2Bx", form);
    }

    [Fact]
    public async Task Microsoft_has_no_revocation_for_public_clients_and_nothing_is_sent()
    {
        var endpoint = new RecordingEndpoint(HttpStatusCode.OK);
        Assert.False(await Create(endpoint).RevokeAsync(OAuthProvider.Microsoft, "refresh-1", Ct));
        Assert.Empty(endpoint.Requests);
    }

    [Fact]
    public async Task An_unreachable_provider_is_reported_as_not_revoked_without_throwing()
    {
        var endpoint = new RecordingEndpoint(HttpStatusCode.OK) { Failure = new HttpRequestException("offline") };
        Assert.False(await Create(endpoint).RevokeAsync(OAuthProvider.Google, "refresh-1", Ct));
    }

    private sealed class NoBrowser : IBrowserLauncher
    {
        public bool Open(Uri uri) => false;
    }

    private sealed class RecordingEndpoint(HttpStatusCode status) : HttpMessageHandler
    {
        public List<(Uri Uri, string Form)> Requests { get; } = [];

        public Exception? Failure { get; init; }

        public string? Body { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Requests.Add((request.RequestUri!, await request.Content!.ReadAsStringAsync(cancellationToken)));
            if (Failure is not null)
            {
                throw Failure;
            }

            return new HttpResponseMessage(status) { Content = new StringContent(Body ?? string.Empty, System.Text.Encoding.UTF8, "application/json") };
        }
    }
}

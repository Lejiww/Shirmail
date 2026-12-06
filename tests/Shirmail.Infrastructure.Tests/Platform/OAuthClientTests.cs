// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Platform.OAuth;

namespace Shirmail.Infrastructure.Tests.Platform;

public sealed class OAuthClientTests
{
    private static readonly OAuthBrowserPage Page = new("Shirmail <sign-in>", "You can close this tab.", "Sign-in failed.");
    private static readonly OAuthClientRegistration Registration = new("client-123", "not-so-secret");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OAuthProviderDefinition Definition(string redirectHost = "127.0.0.1") => OAuthProviderDefinition.For(OAuthProvider.Google) with
    {
        AuthorizationEndpoint = new Uri("https://auth.test/authorize"),
        TokenEndpoint = new Uri("https://auth.test/token"),
        RedirectHost = redirectHost,
    };

    private static OAuthHttpClient Create(FakeTokenEndpoint endpoint, IBrowserLauncher browser, string redirectHost = "127.0.0.1", IReadOnlyList<TimeSpan>? retryDelays = null) => new(
        new Dictionary<OAuthProvider, OAuthClientRegistration> { [OAuthProvider.Google] = Registration },
        _ => Definition(redirectHost),
        new HttpClient(endpoint),
        browser,
        TimeProvider.System,
        NullLogger<OAuthHttpClient>.Instance,
        retryDelays ?? []);

    [Fact]
    public async Task An_unreachable_token_endpoint_is_tried_again_while_the_application_comes_back()
    {
        var delays = new[] { TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1) };
        var recovered = new FakeTokenEndpoint(HttpStatusCode.OK, TokenJson(IdToken(new { email = "ada@gmail.com" }))) { NetworkFailures = 2 };

        var result = await Create(recovered, new SimulatedUser(), retryDelays: delays).AuthorizeAsync(OAuthProvider.Google, null, Page, Ct);

        Assert.Equal("ada@gmail.com", result.EmailAddress);
        Assert.Equal(3, recovered.Forms.Count);
        Assert.All(recovered.Forms, form => Assert.Equal(recovered.Forms[0]["code"], form["code"]));

        var down = new FakeTokenEndpoint(HttpStatusCode.OK, "{}") { NetworkFailures = 10 };
        var error = await Assert.ThrowsAsync<OAuthException>(() => Create(down, new NoBrowser(), retryDelays: delays).RefreshAsync(OAuthProvider.Google, "refresh", Ct));
        Assert.Equal(OAuthError.Unreachable, error.Error);
        Assert.Equal(3, down.Forms.Count);
    }

    [Fact]
    public async Task Sign_in_uses_pkce_and_state_and_reads_the_address_from_the_id_token()
    {
        var endpoint = new FakeTokenEndpoint(HttpStatusCode.OK, TokenJson(IdToken(new { email = "ada@gmail.com", name = "Ada" })));
        var browser = new SimulatedUser();

        var result = await Create(endpoint, browser).AuthorizeAsync(OAuthProvider.Google, "ada@gmail.com", Page, Ct);

        Assert.Equal("ada@gmail.com", result.EmailAddress);
        Assert.Equal("Ada", result.DisplayName);
        Assert.Equal("access", result.Tokens.AccessToken);
        Assert.Equal("refresh", result.Tokens.RefreshToken);
        Assert.InRange(result.Tokens.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(55), DateTimeOffset.UtcNow.AddMinutes(61));

        var authorize = browser.Query!;
        Assert.Equal("client-123", authorize["client_id"]);
        Assert.Equal("code", authorize["response_type"]);
        Assert.Equal("S256", authorize["code_challenge_method"]);
        Assert.Equal("offline", authorize["access_type"]);
        Assert.Equal("ada@gmail.com", authorize["login_hint"]);
        Assert.Contains("https://mail.google.com/", authorize["scope"], StringComparison.Ordinal);
        Assert.StartsWith("http://127.0.0.1:", authorize["redirect_uri"], StringComparison.Ordinal);
        Assert.True(authorize["state"].Length >= 32);

        var form = endpoint.Forms.Single();
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal("the-code", form["code"]);
        Assert.Equal(authorize["redirect_uri"], form["redirect_uri"]);
        Assert.Equal("not-so-secret", form["client_secret"]);
        Assert.InRange(form["code_verifier"].Length, 43, 128);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(authorize["code_challenge"], challenge);

        // The browser was shown the success page, HTML-encoded.
        Assert.Contains("You can close this tab.", browser.FinalPage, StringComparison.Ordinal);
        Assert.Contains("Shirmail &lt;sign-in&gt;", browser.FinalPage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_a_phone_the_browser_is_sent_back_to_the_application_once_the_provider_answered()
    {
        var endpoint = new FakeTokenEndpoint(HttpStatusCode.OK, TokenJson(IdToken(new { email = "ada@gmail.com" })));
        var browser = new PhoneUser();

        var result = await Create(endpoint, browser).AuthorizeAsync(OAuthProvider.Google, null, Page, Ct);

        Assert.Equal("ada@gmail.com", result.EmailAddress);
        var (forged, real) = await browser.Answers!;
        Assert.Equal(HttpStatusCode.BadRequest, forged.Status);
        Assert.Null(forged.Location);
        Assert.Equal(HttpStatusCode.SeeOther, real.Status);
        Assert.Equal(PhoneUser.Address, real.Location);
        Assert.Equal(1, browser.Returns);
    }

    [Fact]
    public async Task On_a_computer_nothing_comes_back_over_the_browser_and_a_closing_page_is_shown()
    {
        var endpoint = new FakeTokenEndpoint(HttpStatusCode.OK, TokenJson(IdToken(new { email = "ada@gmail.com" })));
        var browser = new SimulatedUser();

        await Create(endpoint, browser).AuthorizeAsync(OAuthProvider.Google, null, Page, Ct);

        Assert.Null(((IBrowserLauncher)browser).ReturnAddress);
        Assert.Contains("You can close this tab.", browser.FinalPage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Forged_or_unrelated_requests_are_ignored_until_the_real_redirect_arrives()
    {
        var endpoint = new FakeTokenEndpoint(HttpStatusCode.OK, TokenJson(IdToken(new { email = "ada@gmail.com" })));
        var browser = new SimulatedUser { SendNoiseFirst = true };

        var result = await Create(endpoint, browser).AuthorizeAsync(OAuthProvider.Google, null, Page, Ct);

        Assert.Equal("ada@gmail.com", result.EmailAddress);
        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], browser.NoiseStatuses);
        Assert.Single(endpoint.Forms);
    }

    [Fact]
    public async Task Localhost_redirect_is_answered_for_microsoft_style_registrations()
    {
        var endpoint = new FakeTokenEndpoint(HttpStatusCode.OK, TokenJson(IdToken(new { preferred_username = "ada@outlook.com" })));
        var browser = new SimulatedUser();

        var result = await Create(endpoint, browser, "localhost").AuthorizeAsync(OAuthProvider.Google, null, Page, Ct);

        Assert.StartsWith("http://localhost:", browser.Query!["redirect_uri"], StringComparison.Ordinal);
        Assert.Equal("ada@outlook.com", result.EmailAddress);
    }

    [Fact]
    public async Task Unticked_mail_permission_is_reported_instead_of_a_server_refusal()
    {
        var idToken = IdToken(new { email = "ada@gmail.com" });
        static string Json(string scope, string idToken) =>
            JsonSerializer.Serialize(new { access_token = "access", expires_in = 3599, refresh_token = "refresh", id_token = idToken, scope });

        var refused = new FakeTokenEndpoint(HttpStatusCode.OK, Json("openid https://www.googleapis.com/auth/userinfo.email", idToken));
        var ex = await Assert.ThrowsAsync<OAuthException>(() => Create(refused, new SimulatedUser()).AuthorizeAsync(OAuthProvider.Google, null, Page, Ct));
        Assert.Equal(OAuthError.ScopeNotGranted, ex.Error);

        var granted = new FakeTokenEndpoint(HttpStatusCode.OK, Json("https://www.googleapis.com/auth/userinfo.email openid https://mail.google.com/", idToken));
        Assert.Equal("ada@gmail.com", (await Create(granted, new SimulatedUser()).AuthorizeAsync(OAuthProvider.Google, null, Page, Ct)).EmailAddress);
    }

    [Fact]
    public async Task Refused_consent_is_reported_as_denied_without_calling_the_token_endpoint()
    {
        var endpoint = new FakeTokenEndpoint(HttpStatusCode.OK, "{}");
        var browser = new SimulatedUser { Error = "access_denied" };

        var ex = await Assert.ThrowsAsync<OAuthException>(() => Create(endpoint, browser).AuthorizeAsync(OAuthProvider.Google, null, Page, Ct));

        Assert.Equal(OAuthError.Denied, ex.Error);
        Assert.Empty(endpoint.Forms);
        Assert.Contains("Sign-in failed.", browser.FinalPage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("consent_required", null, OAuthError.AdminApprovalRequired)]
    [InlineData("access_denied", "AADSTS90094: The grant requires admin permission.", OAuthError.AdminApprovalRequired)]
    [InlineData("invalid_client", "AADSTS65001: The user or administrator has not consented to use the application.", OAuthError.AdminApprovalRequired)]
    [InlineData("access_denied", "AADSTS65004: User declined to consent to access the app.", OAuthError.Denied)]
    [InlineData("access_denied", null, OAuthError.Denied)]
    [InlineData("server_error", "AADSTS900941", OAuthError.ProtocolError)]
    public void A_refusal_that_needs_the_organization_s_approval_is_told_apart(string error, string? description, OAuthError expected) =>
        Assert.Equal(expected, OAuthHttpClient.Classify(error, description));

    [Fact]
    public async Task Missing_browser_unconfigured_provider_and_cancellation_are_reported()
    {
        var endpoint = new FakeTokenEndpoint(HttpStatusCode.OK, "{}");
        var noBrowser = await Assert.ThrowsAsync<OAuthException>(() => Create(endpoint, new NoBrowser()).AuthorizeAsync(OAuthProvider.Google, null, Page, Ct));
        Assert.Equal(OAuthError.BrowserUnavailable, noBrowser.Error);

        var unconfigured = await Assert.ThrowsAsync<OAuthException>(() => Create(endpoint, new NoBrowser()).AuthorizeAsync(OAuthProvider.Microsoft, null, Page, Ct));
        Assert.Equal(OAuthError.NotConfigured, unconfigured.Error);
        Assert.False(Create(endpoint, new NoBrowser()).IsConfigured(OAuthProvider.Microsoft));

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = Create(endpoint, new IdleBrowser()).AuthorizeAsync(OAuthProvider.Google, null, Page, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task Refresh_maps_provider_answers_to_error_codes()
    {
        var ok = new FakeTokenEndpoint(HttpStatusCode.OK, """{"access_token":"new","expires_in":"1800","refresh_token":"rotated"}""");
        var tokens = await Create(ok, new NoBrowser()).RefreshAsync(OAuthProvider.Google, "refresh", Ct);
        Assert.Equal(("new", "rotated"), (tokens.AccessToken, tokens.RefreshToken));
        Assert.Equal("refresh_token", ok.Forms.Single()["grant_type"]);
        Assert.Equal("refresh", ok.Forms.Single()["refresh_token"]);

        static async Task<OAuthError> ErrorOf(FakeTokenEndpoint endpoint) =>
            (await Assert.ThrowsAsync<OAuthException>(() => Create(endpoint, new NoBrowser()).RefreshAsync(OAuthProvider.Google, "refresh", Ct))).Error;

        Assert.Equal(OAuthError.InvalidGrant, await ErrorOf(new FakeTokenEndpoint(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""")));
        Assert.Equal(OAuthError.ProtocolError, await ErrorOf(new FakeTokenEndpoint(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""")));
        Assert.Equal(OAuthError.Unreachable, await ErrorOf(new FakeTokenEndpoint(HttpStatusCode.ServiceUnavailable, "<html>down</html>")));
        Assert.Equal(OAuthError.Unreachable, await ErrorOf(new FakeTokenEndpoint(new HttpRequestException("no route"))));
        Assert.Equal(OAuthError.ProtocolError, await ErrorOf(new FakeTokenEndpoint(HttpStatusCode.OK, """{"token_type":"Bearer"}""")));
    }

    [Fact]
    public async Task Calendar_and_profile_tokens_return_the_rotated_refresh_token()
    {
        var endpoint = new FakeTokenEndpoint(HttpStatusCode.OK, """{"access_token":"graph","expires_in":3600,"refresh_token":"rotated"}""");
        var client = new OAuthHttpClient(
            new Dictionary<OAuthProvider, OAuthClientRegistration> { [OAuthProvider.Microsoft] = Registration },
            _ => OAuthProviderDefinition.For(OAuthProvider.Microsoft) with { TokenEndpoint = new Uri("https://auth.test/token") },
            new HttpClient(endpoint),
            new NoBrowser(),
            TimeProvider.System,
            NullLogger<OAuthHttpClient>.Instance);

        var calendar = await client.GetCalendarTokenAsync(OAuthProvider.Microsoft, "refresh", Ct);
        var profile = await client.GetProfileTokenAsync(OAuthProvider.Microsoft, "refresh", Ct);

        Assert.Equal(("graph", "rotated"), (calendar!.AccessToken, calendar.RefreshToken));
        Assert.Equal(("graph", "rotated"), (profile!.AccessToken, profile.RefreshToken));
        Assert.All(endpoint.Forms, form => Assert.StartsWith("https://graph.microsoft.com/", form["scope"], StringComparison.Ordinal));

        // Google reaches the calendar and the profile with the mail token: nothing is requested.
        var google = Create(endpoint, new NoBrowser());
        Assert.Null(await google.GetCalendarTokenAsync(OAuthProvider.Google, "refresh", Ct));
        Assert.Equal(2, endpoint.Forms.Count);
    }

    [Fact]
    public async Task Error_messages_never_contain_tokens_or_response_bodies()
    {
        var endpoint = new FakeTokenEndpoint(HttpStatusCode.BadRequest, """{"error":"invalid_grant refresh=SECRET-VALUE","error_description":"SECRET-VALUE"}""");
        var ex = await Assert.ThrowsAsync<OAuthException>(() => Create(endpoint, new NoBrowser()).RefreshAsync(OAuthProvider.Google, "SECRET-REFRESH", Ct));
        Assert.DoesNotContain("SECRET", ex.Message, StringComparison.Ordinal);
        Assert.Contains("(other)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Registrations_are_read_from_the_provider_files_and_never_invented()
    {
        var directory = Directory.CreateTempSubdirectory("shirmail-oauth-");
        try
        {
            Assert.Empty(OAuthClientRegistrations.Load(directory.FullName));

            File.WriteAllText(Path.Combine(directory.FullName, OAuthClientRegistrations.GoogleFile), """{"installed":{"client_id":"g.apps.googleusercontent.com","client_secret":"GOCSPX-x","redirect_uris":["http://localhost"]}}""");
            File.WriteAllText(Path.Combine(directory.FullName, OAuthClientRegistrations.MicrosoftFile), """{"client_id":" "}""");
            var loaded = OAuthClientRegistrations.Load(directory.FullName);
            Assert.Equal(new OAuthClientRegistration("g.apps.googleusercontent.com", "GOCSPX-x"), loaded[OAuthProvider.Google]);
            Assert.False(loaded.ContainsKey(OAuthProvider.Microsoft));
            Assert.DoesNotContain("GOCSPX", loaded[OAuthProvider.Google].ToString(), StringComparison.Ordinal);

            File.WriteAllText(Path.Combine(directory.FullName, OAuthClientRegistrations.MicrosoftFile), """{"client_id":"00000000-1111-2222-3333-444444444444"}""");
            File.WriteAllText(Path.Combine(directory.FullName, OAuthClientRegistrations.GoogleFile), "not json");
            loaded = OAuthClientRegistrations.Load(directory.FullName);
            Assert.Null(loaded[OAuthProvider.Microsoft].ClientSecret);
            Assert.False(loaded.ContainsKey(OAuthProvider.Google));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Id_token_without_a_valid_address_yields_no_identity()
    {
        Assert.Null(OAuthHttpClient.ReadIdentity(IdToken(new { email = "not an address" })).Email);
        Assert.Null(OAuthHttpClient.ReadIdentity("garbage").Email);
        Assert.Null(OAuthHttpClient.ReadIdentity(null).Email);
    }

    private static string TokenJson(string idToken) =>
        JsonSerializer.Serialize(new { access_token = "access", expires_in = 3599, refresh_token = "refresh", id_token = idToken, token_type = "Bearer" });

    private static string IdToken(object claims)
    {
        static string Part(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{Part("""{"alg":"RS256"}""")}.{Part(JsonSerializer.Serialize(claims))}.signature";
    }

    /// <summary>Plays the provider and the user: reads the authorization URL and calls the redirect URI back.</summary>
    private sealed class SimulatedUser : IBrowserLauncher
    {
        public Dictionary<string, string>? Query { get; private set; }

        public string? Error { get; init; }

        public bool SendNoiseFirst { get; init; }

        public List<HttpStatusCode> NoiseStatuses { get; } = [];

        public string FinalPage => _finished?.GetAwaiter().GetResult() ?? string.Empty;

        private Task<string>? _finished;

        public bool Open(Uri uri)
        {
            Query = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);
            _finished = Task.Run(async () =>
            {
                using var http = new HttpClient();
                var redirect = Query["redirect_uri"];
                var state = Uri.EscapeDataString(Query["state"]);
                if (SendNoiseFirst)
                {
                    NoiseStatuses.Add((await http.GetAsync(new Uri($"{redirect}favicon.ico"))).StatusCode);
                    NoiseStatuses.Add((await http.GetAsync(new Uri($"{redirect}?code=evil&state=forged"))).StatusCode);
                    NoiseStatuses.Add((await http.GetAsync(new Uri($"{redirect}?code=evil"))).StatusCode);
                }

                var answer = Error is null ? $"code=the-code&state={state}&scope=x" : $"error={Error}&state={state}";
                return await http.GetStringAsync(new Uri($"{redirect}?{answer}"));
            });
            return true;
        }
    }

    /// <summary>A browser tab over the application: sent back to it by the redirect, without following it.</summary>
    private sealed class PhoneUser : IBrowserLauncher
    {
        public const string Address = "intent://signin#Intent;scheme=example;package=org.example.mail;end";

        public string? ReturnAddress => Address;

        public int Returns { get; private set; }

        public Task<((HttpStatusCode Status, string? Location) Forged, (HttpStatusCode Status, string? Location) Real)>? Answers { get; private set; }

        public void SignInEnded() => Returns++;

        public bool Open(Uri uri)
        {
            var query = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);
            Answers = Task.Run(async () =>
            {
                using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
                var redirect = query["redirect_uri"];
                using var forged = await http.GetAsync(new Uri($"{redirect}?code=evil&state=forged"));
                using var real = await http.GetAsync(new Uri($"{redirect}?code=the-code&state={Uri.EscapeDataString(query["state"])}"));
                return ((forged.StatusCode, forged.Headers.Location?.OriginalString), (real.StatusCode, real.Headers.Location?.OriginalString));
            });
            return true;
        }
    }

    private sealed class NoBrowser : IBrowserLauncher
    {
        public bool Open(Uri uri) => false;
    }

    private sealed class IdleBrowser : IBrowserLauncher
    {
        public bool Open(Uri uri) => true;
    }

    private sealed class FakeTokenEndpoint : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        private readonly Exception? _failure;

        public FakeTokenEndpoint(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        public FakeTokenEndpoint(Exception failure)
            : this(HttpStatusCode.OK, string.Empty) => _failure = failure;

        public List<Dictionary<string, string>> Forms { get; } = [];

        /// <summary>Requests that fail as if the network were cut before an answer is given.</summary>
        public int NetworkFailures { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://auth.test/token", request.RequestUri!.AbsoluteUri);
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            Forms.Add(form.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1].Replace('+', ' ')), StringComparer.Ordinal));
            if (_failure is not null)
            {
                throw _failure;
            }

            if (NetworkFailures > 0)
            {
                NetworkFailures--;
                throw new HttpRequestException(HttpRequestError.ConnectionError, "network cut");
            }

            return new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, "application/json") };
        }
    }
}

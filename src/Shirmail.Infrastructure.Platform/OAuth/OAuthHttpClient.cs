// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Platform.OAuth;

/// <summary>
/// <see cref="IOAuthClient"/> for desktop public clients: authorization code with PKCE (S256), a
/// random <c>state</c> and a loopback redirect, sign-in in the system browser. The address that
/// signed in is read from the ID token received directly from the token endpoint over TLS
/// (OpenID Connect Core §3.1.3.7 allows skipping its signature check in that case). Tokens, codes
/// and response bodies are never logged.
/// </summary>
public sealed partial class OAuthHttpClient : IOAuthClient
{
    /// <summary>Time left to the user to complete the sign-in in the browser.</summary>
    public static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(10);

    private readonly IReadOnlyDictionary<OAuthProvider, OAuthClientRegistration> _registrations;
    private readonly Func<OAuthProvider, OAuthProviderDefinition> _definitions;
    private readonly HttpClient _http;
    private readonly IBrowserLauncher _browser;
    private readonly TimeProvider _time;
    private readonly ILogger<OAuthHttpClient> _logger;
    private readonly IReadOnlyList<TimeSpan> _networkRetryDelays;

    /// <summary>
    /// Waits before a new attempt when the token endpoint could not be reached. A phone cuts the network of an
    /// application behind the browser tab: the answer of the provider arrives while it is still coming back.
    /// </summary>
    private static readonly TimeSpan[] NetworkRetryDelays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4)];

    public OAuthHttpClient(
        IReadOnlyDictionary<OAuthProvider, OAuthClientRegistration> registrations,
        HttpClient http,
        TimeProvider time,
        ILogger<OAuthHttpClient> logger)
        : this(registrations, OAuthProviderDefinition.For, http, new SystemBrowser(), time, logger)
    {
    }

    /// <summary>Sign-in in the browser given by the platform (a browser tab over the application on a phone).</summary>
    public OAuthHttpClient(
        IReadOnlyDictionary<OAuthProvider, OAuthClientRegistration> registrations,
        HttpClient http,
        IBrowserLauncher? browser,
        TimeProvider time,
        ILogger<OAuthHttpClient> logger)
        : this(registrations, OAuthProviderDefinition.For, http, browser ?? new SystemBrowser(), time, logger)
    {
    }

    internal OAuthHttpClient(
        IReadOnlyDictionary<OAuthProvider, OAuthClientRegistration> registrations,
        Func<OAuthProvider, OAuthProviderDefinition> definitions,
        HttpClient http,
        IBrowserLauncher browser,
        TimeProvider time,
        ILogger<OAuthHttpClient> logger,
        IReadOnlyList<TimeSpan>? networkRetryDelays = null)
    {
        _registrations = registrations;
        _networkRetryDelays = networkRetryDelays ?? NetworkRetryDelays;
        _definitions = definitions;
        _http = http;
        _browser = browser;
        _time = time;
        _logger = logger;
    }

    public bool IsConfigured(OAuthProvider provider) => _registrations.ContainsKey(provider);

    public async Task<OAuthAuthorization> AuthorizeAsync(OAuthProvider provider, string? loginHint, OAuthBrowserPage page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        var registration = Registration(provider);
        var definition = _definitions(provider);
        var verifier = OAuthPkce.NewVerifier();
        var state = OAuthPkce.NewState();

        using var listener = LoopbackRedirectListener.Start();
        var redirectUri = $"http://{definition.RedirectHost}:{listener.Port.ToString(CultureInfo.InvariantCulture)}/";
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = registration.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["scope"] = definition.ConsentScope,
            ["state"] = state,
            ["code_challenge"] = OAuthPkce.Challenge(verifier),
            ["code_challenge_method"] = "S256",
        };
        foreach (var (parameter, value) in definition.ExtraAuthorizationParameters)
        {
            parameters[parameter] = value;
        }

        if (!string.IsNullOrWhiteSpace(loginHint))
        {
            parameters["login_hint"] = loginHint.Trim();
        }

        if (!_browser.Open(new Uri($"{definition.AuthorizationEndpoint}?{Encode(parameters)}")))
        {
            throw new OAuthException(OAuthError.BrowserUnavailable, "The system browser could not be opened.");
        }

        LogWaiting(provider);
        IReadOnlyDictionary<string, string> redirect;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(SignInTimeout);
            try
            {
                redirect = await listener.WaitForRedirectAsync(state, page, timeout.Token, _browser.ReturnAddress).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new OAuthException(OAuthError.TimedOut, "The sign-in was not completed in time.");
            }
        }

        _browser.SignInEnded();

        if (redirect.TryGetValue("error", out var error))
        {
            throw new OAuthException(Classify(error, redirect.GetValueOrDefault("error_description")), $"The provider refused the authorization ({Sanitize(error)}).");
        }

        if (!redirect.TryGetValue("code", out var code) || code.Length == 0)
        {
            throw new OAuthException(OAuthError.ProtocolError, "The redirect carried no authorization code.");
        }

        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = verifier,
        };
        if (definition.ProfileScope is not null || definition.CalendarScope is not null)
        {
            // Consent covered several services: the token must be the mail one.
            form["scope"] = definition.Scope;
        }

        var (tokens, idToken) = await RequestTokensAsync(provider, registration, definition, form, cancellationToken).ConfigureAwait(false);
        var (email, name) = ReadIdentity(idToken);
        if (email is null)
        {
            throw new OAuthException(OAuthError.ProtocolError, "The ID token carried no address.");
        }

        LogAuthorized(provider);
        return new OAuthAuthorization(tokens, email, name);
    }

    public async Task<OAuthTokens> RefreshAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        var registration = Registration(provider);
        var definition = _definitions(provider);
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        };
        if (provider == OAuthProvider.Microsoft)
        {
            // Microsoft issues a token for the scopes requested at each refresh; Google keeps the granted ones.
            form["scope"] = definition.Scope;
        }

        var (tokens, _) = await RequestTokensAsync(provider, registration, definition, form, cancellationToken).ConfigureAwait(false);
        return tokens;
    }

    public async Task<bool> RevokeAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        if (_definitions(provider).RevocationEndpoint is not { } endpoint)
        {
            return false;
        }

        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal) { ["token"] = refreshToken });
            using var response = await _http.PostAsync(endpoint, content, cancellationToken).ConfigureAwait(false);

            // 200: revoked. 400 with invalid_token: already expired or revoked, which is the goal too (RFC 7009 §2.2);
            // any other refusal leaves the authorization in place.
            var revoked = response.IsSuccessStatusCode
                || (response.StatusCode == System.Net.HttpStatusCode.BadRequest && await IsInvalidTokenAsync(response, cancellationToken).ConfigureAwait(false));
            LogRevoked(provider, (int)response.StatusCode);
            return revoked;
        }
        catch (HttpRequestException ex)
        {
            LogRevocationFailed(provider, ex.GetType().Name);
            return false;
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogRevocationFailed(provider, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Whether an error answer (RFC 6749 §5.2 JSON, a few kilobytes at most) says <c>invalid_token</c>.</summary>
    private static async Task<bool> IsInvalidTokenAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        const int MaxErrorBytes = 16 * 1024;
        if (response.Content.Headers.ContentLength > MaxErrorBytes)
        {
            return false;
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[MaxErrorBytes];
            var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(buffer.AsMemory(0, length));
                return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && json.RootElement.TryGetProperty("error", out var error)
                    && error.ValueKind == System.Text.Json.JsonValueKind.String
                    && error.GetString() == "invalid_token";
            }
            catch (System.Text.Json.JsonException)
            {
                return false;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} authorization revocation answered HTTP {Status}")]
    private partial void LogRevoked(OAuthProvider provider, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} authorization could not be revoked ({Error})")]
    private partial void LogRevocationFailed(OAuthProvider provider, string error);

    public async Task<OAuthTokens?> GetProfileTokenAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        var definition = _definitions(provider);
        if (definition.ProfileScope is not { } scope)
        {
            return null;
        }

        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = scope,
        };

        // A rotated refresh token is returned with the access token: it replaces the stored one (it covers every
        // granted scope, mail included).
        var (tokens, _) = await RequestTokensAsync(provider, Registration(provider), definition, form, cancellationToken, checkMailScopes: false).ConfigureAwait(false);
        return tokens;
    }

    public async Task<OAuthTokens?> GetCalendarTokenAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        var definition = _definitions(provider);
        if (definition.CalendarScope is not { } scope)
        {
            return null;
        }

        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = scope,
        };

        // A rotated refresh token is returned with the access token: it replaces the stored one (it covers every
        // granted scope, mail included).
        var (tokens, _) = await RequestTokensAsync(provider, Registration(provider), definition, form, cancellationToken, checkMailScopes: false).ConfigureAwait(false);
        return tokens;
    }

    private async Task<HttpResponseMessage> SendTokenRequestAsync(
        OAuthProvider provider,
        Uri endpoint,
        Dictionary<string, string> form,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(form) };
            request.Headers.Accept.ParseAdd("application/json");
            try
            {
                return await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (attempt < _networkRetryDelays.Count)
            {
                LogTokenRequestRetried(provider, ex.HttpRequestError, attempt + 1);
                await Task.Delay(_networkRetryDelays[attempt], _time, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                LogTokenRequestFailed(provider, $"network ({ex.HttpRequestError})");
                throw new OAuthException(OAuthError.Unreachable, "The token endpoint could not be reached.", ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                LogTokenRequestFailed(provider, "timeout");
                throw new OAuthException(OAuthError.Unreachable, "The token endpoint did not answer in time.", ex);
            }
        }
    }

    private OAuthClientRegistration Registration(OAuthProvider provider) =>
        _registrations.TryGetValue(provider, out var registration)
            ? registration
            : throw new OAuthException(OAuthError.NotConfigured, $"No OAuth client is registered for {provider} in this build.");

    private async Task<(OAuthTokens Tokens, string? IdToken)> RequestTokensAsync(
        OAuthProvider provider,
        OAuthClientRegistration registration,
        OAuthProviderDefinition definition,
        Dictionary<string, string> form,
        CancellationToken cancellationToken,
        bool checkMailScopes = true)
    {
        form["client_id"] = registration.ClientId;
        if (registration.ClientSecret is { } secret)
        {
            form["client_secret"] = secret;
        }

        var response = await SendTokenRequestAsync(provider, definition.TokenEndpoint, form, cancellationToken).ConfigureAwait(false);

        using (response)
        {
            using var document = await ParseAsync(response, cancellationToken).ConfigureAwait(false);
            var root = document?.RootElement;
            if (!response.IsSuccessStatusCode)
            {
                var error = root is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                LogTokenRequestFailed(provider, Sanitize(error ?? ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)));
                var code = error == "invalid_grant"
                    ? OAuthError.InvalidGrant
                    : (int)response.StatusCode >= 500 ? OAuthError.Unreachable : OAuthError.ProtocolError;
                throw new OAuthException(code, $"The token endpoint refused the request ({Sanitize(error)}).");
            }

            if (root is not { ValueKind: JsonValueKind.Object } body || String(body, "access_token") is not { Length: > 0 } accessToken)
            {
                throw new OAuthException(OAuthError.ProtocolError, "The token response carried no access token.");
            }

            if (checkMailScopes)
            {
                CheckMailScopes(provider, definition, String(body, "scope"));
            }

            var lifetime = body.TryGetProperty("expires_in", out var expires) ? ReadSeconds(expires) : null;
            var expiresAt = _time.GetUtcNow().AddSeconds(Math.Clamp(lifetime ?? 3600, 60, 86_400));
            return (new OAuthTokens(accessToken, expiresAt, String(body, "refresh_token")), String(body, "id_token"));
        }
    }

    /// <summary>
    /// Fails early with <see cref="OAuthError.ScopeNotGranted"/> when the user did not grant mail
    /// access: the servers would only answer "invalid credentials". A response without a scope
    /// list (allowed by RFC 6749 when unchanged) is accepted.
    /// </summary>
    private void CheckMailScopes(OAuthProvider provider, OAuthProviderDefinition definition, string? granted)
    {
        if (granted is null)
        {
            LogScopes(provider, "(not listed)");
            return;
        }

        var scopes = granted.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var listed = string.Join(' ', scopes.Select(SanitizeScope));
        LogScopes(provider, listed);
        var missing = definition.MailScopes.Where(s => !scopes.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
        if (missing.Count > 0)
        {
            throw new OAuthException(OAuthError.ScopeNotGranted, "Mail access was not granted on the consent page.");
        }
    }

    private static string SanitizeScope(string scope) =>
        new([.. scope.Take(100).Select(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '/' or '.' or '_' or '-' ? c : '?')]);

    private static async Task<JsonDocument?> ParseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var streamScope = stream.ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static (string? Email, string? Name) ReadIdentity(string? idToken)
    {
        var parts = idToken?.Split('.');
        if (parts is not { Length: 3 })
        {
            return (null, null);
        }

        try
        {
            using var claims = JsonDocument.Parse(OAuthPkce.FromBase64Url(parts[1]));
            var root = claims.RootElement;
            var email = String(root, "email") ?? String(root, "preferred_username");
            return (EmailAddress.TryParse(email, out _) ? email!.Trim() : null, String(root, "name"));
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return (null, null);
        }
    }

    private static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? ReadSeconds(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) => seconds,
        _ => null,
    };

    private static string Encode(Dictionary<string, string> parameters) =>
        string.Join('&', parameters.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));

    /// <summary>
    /// Error codes of RFC 6749 and OpenID Connect. Anything else coming from the provider is
    /// reported as "other", so no provider-controlled text reaches a log or a message.
    /// </summary>
    private static readonly HashSet<string> KnownErrors = new(StringComparer.Ordinal)
    {
        "invalid_request", "unauthorized_client", "access_denied", "unsupported_response_type", "invalid_scope",
        "server_error", "temporarily_unavailable", "invalid_client", "invalid_grant", "unsupported_grant_type",
        "interaction_required", "login_required", "account_selection_required", "consent_required",
    };

    /// <summary>
    /// What a refusal means. Only error codes are read from the description (Microsoft's AADSTS numbers), never
    /// its text: AADSTS90094 and AADSTS65001 say that an administrator of the organization must approve the
    /// application, as does "consent_required".
    /// </summary>
    internal static OAuthError Classify(string error, string? description)
    {
        if (error == "consent_required" || (description is not null && AdminApprovalCodes().IsMatch(description)))
        {
            return OAuthError.AdminApprovalRequired;
        }

        return error == "access_denied" ? OAuthError.Denied : OAuthError.ProtocolError;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\bAADSTS(90094|65001)\b")]
    private static partial System.Text.RegularExpressions.Regex AdminApprovalCodes();

    private static string Sanitize(string? value) => value is not null && KnownErrors.Contains(value) ? value : "other";

    [LoggerMessage(Level = LogLevel.Information, Message = "Waiting for the {Provider} sign-in in the browser")]
    private partial void LogWaiting(OAuthProvider provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} sign-in completed")]
    private partial void LogAuthorized(OAuthProvider provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} granted scopes: {Scopes}")]
    private partial void LogScopes(OAuthProvider provider, string scopes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} token request failed: {Reason}")]
    private partial void LogTokenRequestFailed(OAuthProvider provider, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} token endpoint unreachable ({Error}), attempt {Attempt} retried")]
    private partial void LogTokenRequestRetried(OAuthProvider provider, HttpRequestError error, int attempt);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>Why an OAuth request failed, as a translatable code.</summary>
public enum OAuthError
{
    /// <summary>This build has no client registration for the provider.</summary>
    NotConfigured,

    /// <summary>The user refused access on the provider's page.</summary>
    Denied,

    /// <summary>
    /// The user's organization must approve the application first (a work or school account whose
    /// administrator allows only approved or verified applications).
    /// </summary>
    AdminApprovalRequired,

    /// <summary>The refresh token was revoked or expired: the user must sign in again.</summary>
    InvalidGrant,

    Unreachable,

    /// <summary>The system browser could not be opened.</summary>
    BrowserUnavailable,

    /// <summary>
    /// The user signed in but did not grant access to their mail (Google lets the user untick
    /// each permission on its consent page).
    /// </summary>
    ScopeNotGranted,

    /// <summary>The user did not finish signing in within the allowed time.</summary>
    TimedOut,

    /// <summary>Unexpected answer from the provider (state mismatch, malformed response, missing token).</summary>
    ProtocolError,
}

/// <summary>An OAuth failure; the message never contains a token or a provider response body.</summary>
public sealed class OAuthException : Exception
{
    public OAuthException()
    {
    }

    public OAuthException(string message)
        : base(message)
    {
    }

    public OAuthException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public OAuthException(OAuthError error, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
    }

    public OAuthError Error { get; } = OAuthError.ProtocolError;
}

/// <summary>Tokens returned by a provider. <see cref="ToString"/> never reveals them.</summary>
public sealed record OAuthTokens(string AccessToken, DateTimeOffset ExpiresAt, string? RefreshToken)
{
    public override string ToString() => "OAuthTokens(***)";
}

/// <summary>Result of an interactive sign-in: tokens and the identity they belong to.</summary>
public sealed record OAuthAuthorization(OAuthTokens Tokens, string EmailAddress, string? DisplayName)
{
    public override string ToString() => "OAuthAuthorization(***)";
}

/// <summary>
/// Texts of the page shown in the browser once the provider redirects back to Shirmail. They are
/// supplied by the presentation layer from the language files.
/// </summary>
public sealed record OAuthBrowserPage(string Title, string SuccessMessage, string FailureMessage);

/// <summary>
/// OAuth 2.0 public client (authorization code with PKCE and a loopback redirect, RFC 8252).
/// Failures throw <see cref="OAuthException"/>; cancellation throws <see cref="OperationCanceledException"/>.
/// Implementations never log tokens, codes or provider response bodies.
/// </summary>
public interface IOAuthClient
{
    /// <summary>Whether this build has a client registration for <paramref name="provider"/>.</summary>
    bool IsConfigured(OAuthProvider provider);

    /// <summary>Opens the system browser on the provider's sign-in page and waits for the redirect.</summary>
    Task<OAuthAuthorization> AuthorizeAsync(OAuthProvider provider, string? loginHint, OAuthBrowserPage page, CancellationToken cancellationToken);

    /// <summary>Gets a new access token. The result carries a new refresh token when the provider rotates it.</summary>
    Task<OAuthTokens> RefreshAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken);

    /// <summary>
    /// Gets an access token that reads the user's profile picture when it differs from the mail token
    /// (Microsoft Graph). Null when the mail token reads the profile too (Google). Throws
    /// <see cref="OAuthException"/> when the authorization does not include that scope. The result carries a
    /// new refresh token when the provider rotates it: the caller must keep it in place of the one it sent.
    /// </summary>
    Task<OAuthTokens?> GetProfileTokenAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken) => Task.FromResult<OAuthTokens?>(null);

    /// <summary>
    /// Gets an access token for the user's calendar when it differs from the mail token (Microsoft Graph).
    /// Null when the mail token reaches the calendar too (Google). Throws <see cref="OAuthException"/> when the
    /// authorization does not include that scope. The result carries a new refresh token when the provider
    /// rotates it: the caller must keep it in place of the one it sent.
    /// </summary>
    Task<OAuthTokens?> GetCalendarTokenAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken) => Task.FromResult<OAuthTokens?>(null);

    /// <summary>
    /// Asks the provider to revoke the authorization behind <paramref name="refreshToken"/> (RFC 7009),
    /// when an account is removed. True when the provider confirmed it, or already considered the token
    /// invalid; false when the provider offers no revocation (Microsoft) or could not be reached.
    /// </summary>
    Task<bool> RevokeAsync(OAuthProvider provider, string refreshToken, CancellationToken cancellationToken) => Task.FromResult(false);
}

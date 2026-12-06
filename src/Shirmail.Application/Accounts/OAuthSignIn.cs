// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

public enum OAuthSignInStatus
{
    Added,
    Reconnected,
    NotConfigured,
    AuthorizationFailed,
    ConnectionFailed,
    SecretVaultUnavailable,

    /// <summary>The user signed in with another address than the account being reconnected.</summary>
    WrongAccount,
    AccountNotFound,
}

public sealed record OAuthSignInResult(
    OAuthSignInStatus Status,
    Account? Account = null,
    OAuthError? Error = null,
    ConnectionTestReport? Report = null);

/// <summary>
/// Use cases signing in with an OAuth provider: add an account (sign in, check both servers with the
/// access token, then save the account and the refresh token, or nothing), and sign in again to an
/// existing account whose authorization was revoked or expired.
/// </summary>
public sealed partial class OAuthSignIn
{
    private readonly IOAuthClient _oauth;
    private readonly TestAccountConnection _test;
    private readonly IAccountRepository _accounts;
    private readonly ISecretVault _vault;
    private readonly AccountCredentials _credentials;
    private readonly TimeProvider _time;
    private readonly ILogger<OAuthSignIn> _logger;
    private readonly IReadOnlyList<TimeSpan> _connectionRetryDelays;

    public OAuthSignIn(
        IOAuthClient oauth,
        TestAccountConnection test,
        IAccountRepository accounts,
        ISecretVault vault,
        AccountCredentials credentials,
        TimeProvider time,
        ILogger<OAuthSignIn> logger,
        IReadOnlyList<TimeSpan>? connectionRetryDelays = null)
    {
        _connectionRetryDelays = connectionRetryDelays ?? DefaultConnectionRetryDelays;
        _oauth = oauth;
        _test = test;
        _accounts = accounts;
        _vault = vault;
        _credentials = credentials;
        _time = time;
        _logger = logger;
    }

    public bool IsAvailable(OAuthProvider provider) => _oauth.IsConfigured(provider);

    /// <summary>Waits before testing the connection again when it failed for a reason that may pass.</summary>
    private static readonly TimeSpan[] DefaultConnectionRetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5)];

    private static bool IsTransient(ConnectionTestReport report) =>
        report.IsValid
        && new[] { report.Incoming?.Outcome, report.Outgoing?.Outcome }.All(o =>
            o is null or ProbeOutcome.Success or ProbeOutcome.TlsUnavailable or ProbeOutcome.Unreachable or ProbeOutcome.Timeout);

    /// <param name="loginHint">Address typed by the user, offered to the provider's sign-in page; may be null.</param>
    public async Task<OAuthSignInResult> AddAsync(OAuthProvider provider, OAuthBrowserPage page, CancellationToken cancellationToken, string? loginHint = null)
    {
        if (!_oauth.IsConfigured(provider))
        {
            return new OAuthSignInResult(OAuthSignInStatus.NotConfigured);
        }

        var (authorization, failure) = await AuthorizeAsync(provider, loginHint, page, cancellationToken).ConfigureAwait(false);
        if (authorization is null)
        {
            return failure!;
        }

        var account = Account.CreateOAuth(provider, authorization.DisplayName ?? string.Empty, authorization.EmailAddress, _time.GetUtcNow());
        var credentials = MailCredentials.FromAccessToken(account.UserName, authorization.Tokens.AccessToken);
        var report = await _test.ExecuteAsync(account, credentials, cancellationToken).ConfigureAwait(false);
        for (var attempt = 0; !report.Succeeded && IsTransient(report) && attempt < _connectionRetryDelays.Count; attempt++)
        {
            // Back from the browser, a phone gives the network back to the application a few seconds late.
            LogConnectionRetried(provider, report.Incoming?.Outcome, report.Outgoing?.Outcome, attempt + 1);
            await Task.Delay(_connectionRetryDelays[attempt], _time, cancellationToken).ConfigureAwait(false);
            report = await _test.ExecuteAsync(account, credentials, cancellationToken).ConfigureAwait(false);
        }

        if (!report.Succeeded)
        {
            LogConnectionFailed(provider, report.Incoming?.Outcome, report.Outgoing?.Outcome);
            return new OAuthSignInResult(OAuthSignInStatus.ConnectionFailed, Report: report);
        }

        var key = new SecretKey(account.Id, SecretPurpose.RefreshToken);
        try
        {
            await _vault.StoreAsync(key, authorization.Tokens.RefreshToken!, cancellationToken).ConfigureAwait(false);
        }
        catch (SecretVaultUnavailableException)
        {
            return new OAuthSignInResult(OAuthSignInStatus.SecretVaultUnavailable, Report: report);
        }

        try
        {
            await _accounts.AddAsync(account, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Do not leave an orphan secret behind, and never hide why the account could not be saved.
            await SecretCleanup.DeleteQuietlyAsync(_vault, key, _logger).ConfigureAwait(false);
            throw;
        }

        _credentials.Remember(account.Id, authorization.Tokens);
        LogAdded(account.Id, provider);
        return new OAuthSignInResult(OAuthSignInStatus.Added, account, Report: report);
    }

    public async Task<OAuthSignInResult> ReconnectAsync(AccountId accountId, OAuthBrowserPage page, CancellationToken cancellationToken)
    {
        var account = await _accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (account?.OAuthProvider is not { } provider)
        {
            return new OAuthSignInResult(OAuthSignInStatus.AccountNotFound);
        }

        if (!_oauth.IsConfigured(provider))
        {
            return new OAuthSignInResult(OAuthSignInStatus.NotConfigured, account);
        }

        var (authorization, failure) = await AuthorizeAsync(provider, account.EmailAddress, page, cancellationToken).ConfigureAwait(false);
        if (authorization is null)
        {
            return failure! with { Account = account };
        }

        if (!string.Equals(authorization.EmailAddress, account.EmailAddress, StringComparison.OrdinalIgnoreCase))
        {
            await AbandonAsync(provider, authorization, cancellationToken).ConfigureAwait(false);
            return new OAuthSignInResult(OAuthSignInStatus.WrongAccount, account);
        }

        try
        {
            await _vault.StoreAsync(new SecretKey(account.Id, SecretPurpose.RefreshToken), authorization.Tokens.RefreshToken!, cancellationToken).ConfigureAwait(false);
        }
        catch (SecretVaultUnavailableException)
        {
            return new OAuthSignInResult(OAuthSignInStatus.SecretVaultUnavailable, account);
        }

        _credentials.Remember(account.Id, authorization.Tokens);
        LogReconnected(account.Id);
        return new OAuthSignInResult(OAuthSignInStatus.Reconnected, account);
    }

    /// <summary>
    /// Gives back an authorization obtained for another account than the one asked for: the provider is asked
    /// to revoke it, so that Shirmail does not stay allowed in an account the user did not mean to connect.
    /// Not when one of the user's accounts already signs in to that address (revoking would sign it out).
    /// Best effort, bounded in time.
    /// </summary>
    private async Task AbandonAsync(OAuthProvider provider, OAuthAuthorization authorization, CancellationToken cancellationToken)
    {
        var accounts = await _accounts.ListAsync(cancellationToken).ConfigureAwait(false);
        if (accounts.Any(a => a.OAuthProvider == provider && string.Equals(a.EmailAddress, authorization.EmailAddress, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ManageAccounts.RevocationTimeout);
        try
        {
            var revoked = await _oauth.RevokeAsync(provider, authorization.Tokens.RefreshToken!, timeout.Token).ConfigureAwait(false);
            LogAbandoned(provider, revoked);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogAbandoned(provider, revoked: false);
        }
        catch (OAuthException)
        {
            LogAbandoned(provider, revoked: false);
        }
    }

    private async Task<(OAuthAuthorization? Authorization, OAuthSignInResult? Failure)> AuthorizeAsync(
        OAuthProvider provider,
        string? loginHint,
        OAuthBrowserPage page,
        CancellationToken cancellationToken)
    {
        OAuthAuthorization authorization;
        try
        {
            authorization = await _oauth.AuthorizeAsync(provider, loginHint, page, cancellationToken).ConfigureAwait(false);
        }
        catch (OAuthException ex)
        {
            LogAuthorizationFailed(provider, ex.Error);
            return (null, new OAuthSignInResult(OAuthSignInStatus.AuthorizationFailed, Error: ex.Error));
        }

        // Without a refresh token the account would stop working within the hour.
        if (string.IsNullOrEmpty(authorization.Tokens.RefreshToken) || !EmailAddress.TryParse(authorization.EmailAddress, out _))
        {
            LogAuthorizationFailed(provider, OAuthError.ProtocolError);
            return (null, new OAuthSignInResult(OAuthSignInStatus.AuthorizationFailed, Error: OAuthError.ProtocolError));
        }

        return (authorization, null);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth account {AccountId} added ({Provider})")]
    private partial void LogAdded(AccountId accountId, OAuthProvider provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth authorization for another account given back to {Provider} (revoked: {Revoked})")]
    private partial void LogAbandoned(OAuthProvider provider, bool revoked);

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth account {AccountId} signed in again")]
    private partial void LogReconnected(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OAuth sign-in with {Provider} failed: {Error}")]
    private partial void LogAuthorizationFailed(OAuthProvider provider, OAuthError error);

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth account ({Provider}) connection test failed (incoming={Incoming}, outgoing={Outgoing}), attempt {Attempt} retried")]
    private partial void LogConnectionRetried(OAuthProvider provider, ProbeOutcome? incoming, ProbeOutcome? outgoing, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OAuth account ({Provider}) not added: incoming={Incoming}, outgoing={Outgoing}")]
    private partial void LogConnectionFailed(OAuthProvider provider, ProbeOutcome? incoming, ProbeOutcome? outgoing);
}

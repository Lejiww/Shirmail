// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

public enum CredentialStatus
{
    Available,

    /// <summary>No password is stored for a password account.</summary>
    MissingPassword,

    SecretVaultUnavailable,

    /// <summary>The OAuth sign-in is missing, revoked or expired: the user must sign in again.</summary>
    ReauthorizationRequired,

    /// <summary>The OAuth provider could not be reached to renew the access token.</summary>
    ProviderUnreachable,
}

public sealed record CredentialResult(CredentialStatus Status, MailCredentials? Credentials = null);

/// <summary>
/// Resolves the credentials of an account: the stored password, or an OAuth access token kept in
/// memory and renewed from the refresh token in the OS vault shortly before it expires. Every use of
/// an account's refresh token (renewal, calendar or profile token) is serialized under one lock per
/// account, because providers may rotate it: a use never reads a token another one is replacing.
/// </summary>
public sealed partial class AccountCredentials
{
    /// <summary>An access token is renewed when it expires within this delay.</summary>
    public static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<AccountId, OAuthTokens> _accessTokens = new();
    private readonly ConcurrentDictionary<AccountId, SemaphoreSlim> _gates = new();
    private readonly ISecretVault _vault;
    private readonly IOAuthClient _oauth;
    private readonly TimeProvider _time;
    private readonly ILogger<AccountCredentials> _logger;

    public AccountCredentials(ISecretVault vault, IOAuthClient oauth, TimeProvider time, ILogger<AccountCredentials> logger)
    {
        _vault = vault;
        _oauth = oauth;
        _time = time;
        _logger = logger;
    }

    public async Task<CredentialResult> GetAsync(Account account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.OAuthProvider is { } provider
            ? await GetAccessTokenAsync(account, provider, cancellationToken).ConfigureAwait(false)
            : await GetPasswordAsync(account, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Credentials for the account's calendar server: the mail ones, except where the calendar is another
    /// service of the provider (Microsoft Graph), whose own token is asked for each time (short-lived, never kept).
    /// </summary>
    public async Task<CredentialResult> GetCalendarAsync(Account account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.OAuthProvider is not { } provider)
        {
            return await GetPasswordAsync(account, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await WithRefreshTokenAsync(account, provider, _oauth.GetCalendarTokenAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (OAuthException ex)
        {
            LogRefreshFailed(account.Id, ex.Error);
            return new CredentialResult(ex.Error == OAuthError.Unreachable ? CredentialStatus.ProviderUnreachable : CredentialStatus.ReauthorizationRequired);
        }
    }

    /// <summary>
    /// An access token that reads the account's profile picture: the provider's own one where the profile is
    /// another service (Microsoft Graph), else the mail one; none for a password account. Throws
    /// <see cref="OAuthException"/> when the authorization does not include the profile scope.
    /// </summary>
    public async Task<CredentialResult> GetProfileAsync(Account account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.OAuthProvider is { } provider
            ? await WithRefreshTokenAsync(account, provider, _oauth.GetProfileTokenAsync, cancellationToken).ConfigureAwait(false)
            : new CredentialResult(CredentialStatus.ReauthorizationRequired);
    }

    /// <summary>
    /// Asks <paramref name="request"/> for a token of another service with the stored refresh token, under the
    /// account's lock; when the service takes the mail token (null), the mail token, renewed if needed. A refresh
    /// token rotated by that request replaces the stored one before the lock is released.
    /// </summary>
    private async Task<CredentialResult> WithRefreshTokenAsync(
        Account account,
        OAuthProvider provider,
        Func<OAuthProvider, string, CancellationToken, Task<OAuthTokens?>> request,
        CancellationToken cancellationToken)
    {
        var gate = _gates.GetOrAdd(account.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var key = new SecretKey(account.Id, SecretPurpose.RefreshToken);
            string? refreshToken;
            try
            {
                refreshToken = await _vault.GetAsync(key, cancellationToken).ConfigureAwait(false);
            }
            catch (SecretVaultUnavailableException)
            {
                LogVault(account.Id);
                return new CredentialResult(CredentialStatus.SecretVaultUnavailable);
            }

            if (string.IsNullOrEmpty(refreshToken))
            {
                return new CredentialResult(CredentialStatus.ReauthorizationRequired);
            }

            if (await request(provider, refreshToken, cancellationToken).ConfigureAwait(false) is not { } tokens)
            {
                return TryFresh(account) ?? await RenewAsync(account, provider, cancellationToken).ConfigureAwait(false);
            }

            await KeepRotatedAsync(account.Id, key, refreshToken, tokens).ConfigureAwait(false);
            return new CredentialResult(CredentialStatus.Available, MailCredentials.FromAccessToken(account.UserName, tokens.AccessToken, tokens.ExpiresAt));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// A fingerprint of how the account signs in (its server, its user name and the stored password or authorization):
    /// it changes as soon as the user gives another one. The secret cannot be read back from it.
    /// </summary>
    public async Task<string> FingerprintAsync(Account account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        string? secret = null;
        try
        {
            secret = await _vault.GetAsync(new SecretKey(account.Id, account.UsesOAuth ? SecretPurpose.RefreshToken : SecretPurpose.Password), cancellationToken).ConfigureAwait(false);
        }
        catch (SecretVaultUnavailableException)
        {
            LogVault(account.Id);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', account.Incoming.Host, account.UserName, secret))));
    }

    /// <summary>Forgets the cached access token, typically after the server rejected it.</summary>
    public void Invalidate(AccountId accountId) => _accessTokens.TryRemove(accountId, out _);

    /// <summary>Keeps the access token obtained by an interactive sign-in, so the first use does not renew it.</summary>
    public void Remember(AccountId accountId, OAuthTokens tokens) => _accessTokens[accountId] = tokens;

    private async Task<CredentialResult> GetPasswordAsync(Account account, CancellationToken cancellationToken)
    {
        string? password;
        try
        {
            password = await _vault.GetAsync(new SecretKey(account.Id, SecretPurpose.Password), cancellationToken).ConfigureAwait(false);
        }
        catch (SecretVaultUnavailableException)
        {
            LogVault(account.Id);
            return new CredentialResult(CredentialStatus.SecretVaultUnavailable);
        }

        return string.IsNullOrEmpty(password)
            ? new CredentialResult(CredentialStatus.MissingPassword)
            : new CredentialResult(CredentialStatus.Available, new MailCredentials(account.UserName, password));
    }

    private async Task<CredentialResult> GetAccessTokenAsync(Account account, OAuthProvider provider, CancellationToken cancellationToken)
    {
        if (TryFresh(account) is { } cached)
        {
            return cached;
        }

        var gate = _gates.GetOrAdd(account.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another caller may have renewed the token while this one was waiting.
            return TryFresh(account) ?? await RenewAsync(account, provider, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private CredentialResult? TryFresh(Account account) =>
        _accessTokens.TryGetValue(account.Id, out var tokens) && tokens.ExpiresAt - ExpiryMargin > _time.GetUtcNow()
            ? new CredentialResult(CredentialStatus.Available, MailCredentials.FromAccessToken(account.UserName, tokens.AccessToken, tokens.ExpiresAt))
            : null;

    private async Task<CredentialResult> RenewAsync(Account account, OAuthProvider provider, CancellationToken cancellationToken)
    {
        var key = new SecretKey(account.Id, SecretPurpose.RefreshToken);
        string? refreshToken;
        try
        {
            refreshToken = await _vault.GetAsync(key, cancellationToken).ConfigureAwait(false);
        }
        catch (SecretVaultUnavailableException)
        {
            LogVault(account.Id);
            return new CredentialResult(CredentialStatus.SecretVaultUnavailable);
        }

        if (string.IsNullOrEmpty(refreshToken))
        {
            return new CredentialResult(CredentialStatus.ReauthorizationRequired);
        }

        OAuthTokens tokens;
        try
        {
            tokens = await _oauth.RefreshAsync(provider, refreshToken, cancellationToken).ConfigureAwait(false);
        }
        catch (OAuthException ex)
        {
            LogRefreshFailed(account.Id, ex.Error);
            return new CredentialResult(ex.Error == OAuthError.Unreachable
                ? CredentialStatus.ProviderUnreachable
                : CredentialStatus.ReauthorizationRequired);
        }

        await KeepRotatedAsync(account.Id, key, refreshToken, tokens).ConfigureAwait(false);
        _accessTokens[account.Id] = tokens;
        LogRenewed(account.Id);
        return new CredentialResult(CredentialStatus.Available, MailCredentials.FromAccessToken(account.UserName, tokens.AccessToken, tokens.ExpiresAt));
    }

    /// <summary>
    /// Stores the refresh token the provider rotated with <paramref name="tokens"/>, if any; called under the
    /// account's lock. The store is not cancelled: the provider may already have invalidated the previous token.
    /// </summary>
    private async Task KeepRotatedAsync(AccountId accountId, SecretKey key, string usedRefreshToken, OAuthTokens tokens)
    {
        if (tokens.RefreshToken is not { Length: > 0 } rotated || rotated == usedRefreshToken)
        {
            return;
        }

        try
        {
            await _vault.StoreAsync(key, rotated, CancellationToken.None).ConfigureAwait(false);
        }
        catch (SecretVaultUnavailableException)
        {
            // The previous refresh token may stop working; the next renewal will ask the user to sign in.
            LogVault(accountId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Credential store unavailable for account {AccountId}")]
    private partial void LogVault(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Access token renewal failed for account {AccountId}: {Error}")]
    private partial void LogRefreshFailed(AccountId accountId, OAuthError error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Access token renewed for account {AccountId}")]
    private partial void LogRenewed(AccountId accountId);
}

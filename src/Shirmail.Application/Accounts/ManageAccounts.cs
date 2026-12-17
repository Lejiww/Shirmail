// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

public enum PasswordChangeStatus
{
    Changed,
    Invalid,
    ConnectionFailed,
    SecretVaultUnavailable,
    AccountNotFound,
}

/// <summary>
/// Use cases editing or removing accounts. Removing an account deletes only local data (cache,
/// drafts, outbox, pending operations, stored password or refresh token); messages on the server are untouched.
/// </summary>
public sealed partial class ManageAccounts
{
    private readonly IAccountRepository _accounts;
    private readonly ISecretVault _vault;
    private readonly TestAccountConnection _test;
    private readonly ILogger<ManageAccounts> _logger;
    private readonly IOAuthClient? _oauth;
    private readonly AccountCredentials? _credentials;
    private readonly MailAccess? _access;
    private readonly EditAccountConnection? _connection;
    private readonly AccountPictures? _pictures;

    /// <summary>Longest wait for the provider to revoke a removed account's authorization.</summary>
    public static readonly TimeSpan RevocationTimeout = TimeSpan.FromSeconds(10);

    /// <param name="credentials">When given, the access token kept in memory is forgotten when the account goes.</param>
    /// <param name="access">When given, the connections kept open for the account are closed when it goes or its password changes.</param>
    /// <param name="connection">When given, <see cref="SaveSettingsAsync"/> can change the servers of a password account.</param>
    /// <param name="pictures">When given, <see cref="SaveSettingsAsync"/> keeps an image chosen for the account.</param>
    private readonly Smime.ISmimeKeyStore? _smime;

    public ManageAccounts(
        IAccountRepository accounts,
        ISecretVault vault,
        TestAccountConnection test,
        ILogger<ManageAccounts> logger,
        IOAuthClient? oauth = null,
        AccountCredentials? credentials = null,
        MailAccess? access = null,
        EditAccountConnection? connection = null,
        AccountPictures? pictures = null,
        Smime.ISmimeKeyStore? smime = null)
    {
        _smime = smime;
        _connection = connection;
        _pictures = pictures;
        _accounts = accounts;
        _vault = vault;
        _test = test;
        _logger = logger;
        _oauth = oauth;
        _credentials = credentials;
        _access = access;
    }

    /// <summary>
    /// Puts the accounts in this order (the navigation, the "From" list). Accounts left out keep their
    /// place after the ones given.
    /// </summary>
    public async Task ReorderAsync(IReadOnlyList<AccountId> order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        var accounts = await _accounts.ListAsync(cancellationToken).ConfigureAwait(false);
        var ranked = order.Distinct().Select(id => accounts.FirstOrDefault(a => a.Id == id)).OfType<Account>()
            .Concat(accounts.Where(a => !order.Contains(a.Id)))
            .ToList();
        for (var i = 0; i < ranked.Count; i++)
        {
            if (ranked[i].SortOrder != i)
            {
                await _accounts.UpdateAsync(ranked[i] with { SortOrder = i }, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Stores a new password only after both servers accepted it.</summary>
    public async Task<(PasswordChangeStatus Status, ConnectionTestReport? Report)> ChangePasswordAsync(AccountId id, string password, CancellationToken cancellationToken)
    {
        var account = await _accounts.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (account is null)
        {
            return (PasswordChangeStatus.AccountNotFound, null);
        }

        if (account.UsesOAuth)
        {
            // These accounts have no password: the user signs in again instead (OAuthSignIn.ReconnectAsync).
            return (PasswordChangeStatus.Invalid, null);
        }

        var report = await _test.ExecuteAsync(account.ToSettings(), password, cancellationToken).ConfigureAwait(false);
        if (!report.IsValid)
        {
            return (PasswordChangeStatus.Invalid, report);
        }

        if (!report.Succeeded)
        {
            return (PasswordChangeStatus.ConnectionFailed, report);
        }

        try
        {
            await _vault.StoreAsync(new SecretKey(id, SecretPurpose.Password), password, cancellationToken).ConfigureAwait(false);
        }
        catch (SecretVaultUnavailableException)
        {
            return (PasswordChangeStatus.SecretVaultUnavailable, report);
        }

        // Connections signed in with the former password are not reused.
        if (_access is not null)
        {
            await _access.ReleaseAsync(id).ConfigureAwait(false);
        }

        LogPasswordChanged(id);
        return (PasswordChangeStatus.Changed, report);
    }

    /// <summary>Removes the account from this computer. The caller must have obtained an explicit confirmation.</summary>
    public async Task<bool> RemoveAsync(AccountId id, CancellationToken cancellationToken)
    {
        if (await _accounts.GetAsync(id, cancellationToken).ConfigureAwait(false) is not { } account)
        {
            return false;
        }

        try
        {
            await RevokeAsync(account, cancellationToken).ConfigureAwait(false);
            await _vault.DeleteAsync(new SecretKey(id, SecretPurpose.Password), cancellationToken).ConfigureAwait(false);
            await _vault.DeleteAsync(new SecretKey(id, SecretPurpose.RefreshToken), cancellationToken).ConfigureAwait(false);

            // Its S/MIME keys go with it (the confirmation warned that its encrypted mail becomes unreadable here).
            if (_smime is not null)
            {
                await _smime.DeleteAccountAsync(id, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SecretVaultUnavailableException)
        {
            // The local data is removed anyway; the secret left in the OS store is logged so that it can be removed by hand.
            LogSecretNotDeleted(id);
        }

        // Nothing signed in stays behind: neither the access token in memory nor an open connection.
        _credentials?.Invalidate(id);
        if (_access is not null)
        {
            await _access.ReleaseAsync(id).ConfigureAwait(false);
        }

        await _accounts.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        LogRemoved(id);
        return true;
    }

    /// <summary>
    /// Asks the provider to revoke an OAuth account's authorization before its token is forgotten, so
    /// that Shirmail no longer appears among the apps allowed in the user's account. Best effort: the
    /// account is removed from this computer whatever the provider answers.
    /// </summary>
    private async Task RevokeAsync(Account account, CancellationToken cancellationToken)
    {
        if (_oauth is null || account.OAuthProvider is not { } provider
            || await _vault.GetAsync(new SecretKey(account.Id, SecretPurpose.RefreshToken), cancellationToken).ConfigureAwait(false) is not { Length: > 0 } token)
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RevocationTimeout);
        try
        {
            var revoked = await _oauth.RevokeAsync(provider, token, timeout.Token).ConfigureAwait(false);
            LogRevocation(account.Id, provider, revoked);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogRevocation(account.Id, provider, revoked: false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Authorization of account {AccountId} at {Provider} revoked: {Revoked}")]
    private partial void LogRevocation(AccountId accountId, OAuthProvider provider, bool revoked);

    [LoggerMessage(Level = LogLevel.Information, Message = "Password updated for account {AccountId}")]
    private partial void LogPasswordChanged(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} removed from this computer")]
    private partial void LogRemoved(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stored secrets of account {AccountId} could not be deleted (credential store unavailable)")]
    private partial void LogSecretNotDeleted(AccountId accountId);
}

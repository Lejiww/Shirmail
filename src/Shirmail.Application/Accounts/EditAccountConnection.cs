// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

public enum ConnectionCheckStatus
{
    /// <summary>Both servers accepted the connection (and, for a save, the settings are stored).</summary>
    Succeeded,

    /// <summary>The settings are not valid: see <see cref="ConnectionCheck.Report"/>.</summary>
    Invalid,

    /// <summary>A server refused or could not be reached: see <see cref="ConnectionCheck.Report"/>.</summary>
    Failed,

    /// <summary>No password is stored and none was given.</summary>
    MissingPassword,

    /// <summary>The OAuth sign-in must be done again.</summary>
    SignInRequired,

    /// <summary>The OAuth provider could not be reached to renew the access token.</summary>
    ProviderUnreachable,

    SecretVaultUnavailable,

    AccountNotFound,

    /// <summary>The servers of an account signed in with a provider are fixed and cannot be edited.</summary>
    NotEditable,
}

public sealed record ConnectionCheck(ConnectionCheckStatus Status, ConnectionTestReport? Report = null)
{
    public bool Succeeded => Status == ConnectionCheckStatus.Succeeded;
}

/// <summary>
/// The connection of an existing account, from its settings: test the servers with the stored
/// credentials (or a new password), and change the user name, the servers or the password only
/// once both servers accepted them. Nothing is stored after a failed test.
/// </summary>
public sealed partial class EditAccountConnection
{
    private readonly IAccountRepository _accounts;
    private readonly ISecretVault _vault;
    private readonly AccountCredentials _credentials;
    private readonly TestAccountConnection _test;
    private readonly ILogger<EditAccountConnection> _logger;

    public EditAccountConnection(
        IAccountRepository accounts,
        ISecretVault vault,
        AccountCredentials credentials,
        TestAccountConnection test,
        ILogger<EditAccountConnection> logger)
    {
        _accounts = accounts;
        _vault = vault;
        _credentials = credentials;
        _test = test;
        _logger = logger;
    }

    /// <summary>
    /// Tests the account as saved, or with <paramref name="settings"/> (a password account being edited).
    /// The password is <paramref name="password"/> when given, the stored one otherwise.
    /// </summary>
    public async Task<ConnectionCheck> TestAsync(
        AccountId id,
        CancellationToken cancellationToken,
        ManualAccountSettings? settings = null,
        string? password = null)
    {
        var account = await _accounts.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (account is null)
        {
            return new ConnectionCheck(ConnectionCheckStatus.AccountNotFound);
        }

        if (account.UsesOAuth)
        {
            var result = await _credentials.GetAsync(account, cancellationToken).ConfigureAwait(false);
            if (result.Credentials is not { } credentials)
            {
                return new ConnectionCheck(StatusOf(result.Status));
            }

            var report = await _test.ExecuteAsync(account, credentials, cancellationToken).ConfigureAwait(false);
            return Checked(report);
        }

        var secret = await PasswordAsync(account, password, cancellationToken).ConfigureAwait(false);
        if (secret.Status is { } status)
        {
            return new ConnectionCheck(status);
        }

        return Checked(await _test.ExecuteAsync(WithKeptPins(account, settings ?? account.ToSettings()), secret.Password!, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Saves the user name and servers of a password account (and its new password when given), after a
    /// successful test of both servers. A certificate trusted earlier stays trusted while the server
    /// keeps its name and port.
    /// </summary>
    public async Task<ConnectionCheck> SaveAsync(
        AccountId id,
        string userName,
        ServerEndpoint incoming,
        ServerEndpoint outgoing,
        string? newPassword,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(outgoing);
        var account = await _accounts.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (account is null)
        {
            return new ConnectionCheck(ConnectionCheckStatus.AccountNotFound);
        }

        if (account.UsesOAuth)
        {
            return new ConnectionCheck(ConnectionCheckStatus.NotEditable);
        }

        var settings = WithKeptPins(account, account.ToSettings() with
        {
            UserName = (userName ?? string.Empty).Trim(),
            Incoming = incoming,
            Outgoing = outgoing,
        });
        var check = await TestAsync(id, cancellationToken, settings, newPassword).ConfigureAwait(false);
        if (!check.Succeeded)
        {
            return check;
        }

        // The password and the servers go together: a password stored for servers that could not be saved
        // is put back as it was.
        var key = new SecretKey(id, SecretPurpose.Password);
        string? previous = null;
        if (!string.IsNullOrEmpty(newPassword))
        {
            try
            {
                previous = await _vault.GetAsync(key, cancellationToken).ConfigureAwait(false);
                await _vault.StoreAsync(key, newPassword, cancellationToken).ConfigureAwait(false);
            }
            catch (SecretVaultUnavailableException)
            {
                return new ConnectionCheck(ConnectionCheckStatus.SecretVaultUnavailable, check.Report);
            }
        }

        var updated = account with { UserName = settings.UserName, Incoming = settings.Incoming, Outgoing = settings.Outgoing };
        if (updated != account)
        {
            try
            {
                // Once the password is stored, the servers are saved even if the caller gives up now.
                await _accounts.UpdateAsync(updated, CancellationToken.None).ConfigureAwait(false);
            }
            catch when (!string.IsNullOrEmpty(newPassword))
            {
                await RestorePasswordAsync(key, previous).ConfigureAwait(false);
                throw;
            }
        }

        var passwordChanged = !string.IsNullOrEmpty(newPassword);
        LogSaved(id, passwordChanged);
        return check;
    }

    /// <summary>Puts the former password back (or removes the new one); a failure is logged, never thrown over the original one.</summary>
    private async Task RestorePasswordAsync(SecretKey key, string? previous)
    {
        if (string.IsNullOrEmpty(previous))
        {
            await SecretCleanup.DeleteQuietlyAsync(_vault, key, _logger).ConfigureAwait(false);
            return;
        }

        try
        {
            await _vault.StoreAsync(key, previous, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogRestoreFailed(key.AccountId, ex.GetType().Name);
        }
    }

    private static ConnectionCheck Checked(ConnectionTestReport report) => new(
        !report.IsValid ? ConnectionCheckStatus.Invalid : report.Succeeded ? ConnectionCheckStatus.Succeeded : ConnectionCheckStatus.Failed,
        report);

    private static ConnectionCheckStatus StatusOf(CredentialStatus status) => status switch
    {
        CredentialStatus.MissingPassword => ConnectionCheckStatus.MissingPassword,
        CredentialStatus.SecretVaultUnavailable => ConnectionCheckStatus.SecretVaultUnavailable,
        CredentialStatus.ProviderUnreachable => ConnectionCheckStatus.ProviderUnreachable,
        _ => ConnectionCheckStatus.SignInRequired,
    };

    /// <summary>The certificate pinned for a server is kept only while its name and port are unchanged.</summary>
    private static ManualAccountSettings WithKeptPins(Account account, ManualAccountSettings settings) => settings with
    {
        Incoming = KeepPin(account.Incoming, settings.Incoming),
        Outgoing = KeepPin(account.Outgoing, settings.Outgoing),
    };

    private static ServerEndpoint KeepPin(ServerEndpoint saved, ServerEndpoint edited) =>
        edited.PinnedCertificateSha256 is null
        && saved.PinnedCertificateSha256 is { } pin
        && string.Equals(saved.Host, edited.Host, StringComparison.OrdinalIgnoreCase)
        && saved.Port == edited.Port
            ? edited.WithPinnedCertificate(pin)
            : edited;

    private async Task<(string? Password, ConnectionCheckStatus? Status)> PasswordAsync(Account account, string? given, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(given))
        {
            return (given, null);
        }

        try
        {
            var stored = await _vault.GetAsync(new SecretKey(account.Id, SecretPurpose.Password), cancellationToken).ConfigureAwait(false);
            return string.IsNullOrEmpty(stored) ? (null, ConnectionCheckStatus.MissingPassword) : (stored, null);
        }
        catch (SecretVaultUnavailableException)
        {
            return (null, ConnectionCheckStatus.SecretVaultUnavailable);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Former password of account {AccountId} could not be put back ({ExceptionType})")]
    private partial void LogRestoreFailed(AccountId accountId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection settings of account {AccountId} saved after a successful test (new password: {NewPassword})")]
    private partial void LogSaved(AccountId accountId, bool newPassword);
}

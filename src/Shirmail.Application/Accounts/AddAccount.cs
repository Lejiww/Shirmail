// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

public enum AddAccountStatus
{
    Added,
    ConnectionFailed,
    SecretVaultUnavailable,
}

public sealed record AddAccountResult(AddAccountStatus Status, ConnectionTestReport Report, Account? Account);

/// <summary>
/// Use case: test the connection, then persist the account settings and store the password in
/// the OS credential store. Either both are saved or nothing is (rollback on vault failure).
/// </summary>
public sealed partial class AddAccount
{
    private readonly TestAccountConnection _test;
    private readonly IAccountRepository _accounts;
    private readonly ISecretVault _vault;
    private readonly TimeProvider _time;
    private readonly ILogger<AddAccount> _logger;

    public AddAccount(TestAccountConnection test, IAccountRepository accounts, ISecretVault vault, TimeProvider time, ILogger<AddAccount> logger)
    {
        _test = test;
        _accounts = accounts;
        _vault = vault;
        _time = time;
        _logger = logger;
    }

    public async Task<AddAccountResult> ExecuteAsync(ManualAccountSettings settings, string password, CancellationToken cancellationToken)
    {
        var report = await _test.ExecuteAsync(settings, password, cancellationToken).ConfigureAwait(false);
        if (!report.Succeeded)
        {
            return new AddAccountResult(AddAccountStatus.ConnectionFailed, report, null);
        }

        var account = Account.Create(settings, _time.GetUtcNow());
        var key = new SecretKey(account.Id, SecretPurpose.Password);
        try
        {
            await _vault.StoreAsync(key, password, cancellationToken).ConfigureAwait(false);
        }
        catch (SecretVaultUnavailableException)
        {
            LogVaultUnavailable();
            return new AddAccountResult(AddAccountStatus.SecretVaultUnavailable, report, null);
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

        LogAdded(account.Id);
        return new AddAccountResult(AddAccountStatus.Added, report, account);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} added")]
    private partial void LogAdded(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account not added: the OS credential store is unavailable")]
    private partial void LogVaultUnavailable();
}

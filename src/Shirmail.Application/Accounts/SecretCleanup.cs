// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;

namespace Shirmail.Application.Accounts;

/// <summary>Removal of a secret stored for an account that could not be saved, while another failure is being reported.</summary>
internal static partial class SecretCleanup
{
    /// <summary>
    /// Deletes <paramref name="key"/> from the vault. A failure is logged (its type, and the account so the
    /// secret can be removed by hand) and never thrown: the caller rethrows the failure that matters.
    /// </summary>
    public static async Task DeleteQuietlyAsync(ISecretVault vault, SecretKey key, ILogger logger)
    {
        try
        {
            await vault.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogNotDeleted(logger, key.AccountId, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Secret of account {AccountId} left in the credential store ({ExceptionType}); it can be removed by hand")]
    private static partial void LogNotDeleted(ILogger logger, Domain.Accounts.AccountId accountId, string exceptionType);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

public sealed partial class ManageAccounts
{
    /// <summary>
    /// Saves the notification settings of an account: whether its new mail is notified and, in
    /// <paramref name="notifications"/>, the settings it has of its own (null: those shared by all accounts).
    /// Nothing else of the account changes. Returns the account as saved, or null when it no longer exists.
    /// </summary>
    public async Task<Account?> SetNotificationsAsync(AccountId id, bool notifyNewMail, AccountNotifications? notifications, CancellationToken cancellationToken)
    {
        if (await _accounts.GetAsync(id, cancellationToken).ConfigureAwait(false) is not { } account)
        {
            return null;
        }

        var updated = account with { NotifyNewMail = notifyNewMail, Notifications = notifications };
        if (updated != account)
        {
            await _accounts.UpdateAsync(updated, cancellationToken).ConfigureAwait(false);
        }

        return updated;
    }
}

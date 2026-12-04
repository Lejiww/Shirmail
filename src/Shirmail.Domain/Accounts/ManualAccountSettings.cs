// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Accounts;

/// <summary>
/// Settings entered manually for an IMAP + SMTP account. Holds no secret:
/// passwords travel separately and are never part of this model.
/// </summary>
public sealed record ManualAccountSettings(
    string DisplayName,
    string EmailAddress,
    string UserName,
    ServerEndpoint Incoming,
    ServerEndpoint Outgoing)
{
    public IReadOnlyList<AccountValidationError> Validate()
    {
        var errors = new List<AccountValidationError>();
        if (!Accounts.EmailAddress.TryParse(EmailAddress, out _))
        {
            errors.Add(new AccountValidationError(ServerRole.Account, AccountField.EmailAddress));
        }

        if (string.IsNullOrWhiteSpace(UserName))
        {
            errors.Add(new AccountValidationError(ServerRole.Account, AccountField.UserName));
        }

        if (DisplayName is { Length: > 200 })
        {
            errors.Add(new AccountValidationError(ServerRole.Account, AccountField.DisplayName));
        }

        errors.AddRange(Incoming.Validate(ServerRole.Incoming));
        errors.AddRange(Outgoing.Validate(ServerRole.Outgoing));
        return errors;
    }
}

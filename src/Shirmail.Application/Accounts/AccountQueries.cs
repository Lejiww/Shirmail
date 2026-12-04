// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>Read-side access to configured accounts for the presentation layer.</summary>
public sealed class AccountQueries
{
    private readonly IAccountRepository _accounts;

    public AccountQueries(IAccountRepository accounts) => _accounts = accounts;

    public Task<IReadOnlyList<Account>> ListAsync(CancellationToken cancellationToken) => _accounts.ListAsync(cancellationToken);
}

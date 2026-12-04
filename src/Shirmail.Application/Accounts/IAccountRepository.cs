// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>Persists account settings (never secrets).</summary>
public interface IAccountRepository
{
    Task<IReadOnlyList<Account>> ListAsync(CancellationToken cancellationToken);

    Task<Account?> GetAsync(AccountId id, CancellationToken cancellationToken);

    Task AddAsync(Account account, CancellationToken cancellationToken);

    Task UpdateAsync(Account account, CancellationToken cancellationToken);

    /// <summary>Deletes the account and, by cascade, its local cache. Server data is untouched.</summary>
    Task DeleteAsync(AccountId id, CancellationToken cancellationToken);
}

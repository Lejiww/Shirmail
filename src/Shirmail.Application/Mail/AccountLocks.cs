// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Mail;

/// <summary>What a lock of <see cref="AccountLocks"/> keeps to one at a time for an account.</summary>
public enum AccountWork
{
    /// <summary>Reading or rewriting the mailbox: synchronization, clean-up, folder changes.</summary>
    Mailbox,

    /// <summary>Replaying the queue of pending operations.</summary>
    Operations,

    /// <summary>Sending the outbox.</summary>
    Outbox,

    /// <summary>Sorting new mail (sender lists, rules, clean-up).</summary>
    Sorting,
}

/// <summary>
/// The locks that keep each kind of work of an account to one at a time, shared by the use cases
/// that must not overlap (one instance for the application, registered as a singleton). Use cases
/// built without it share <see cref="Shared"/>.
/// </summary>
public sealed class AccountLocks
{
    private readonly ConcurrentDictionary<(AccountId Account, AccountWork Work), SemaphoreSlim> _locks = new();

    /// <summary>The instance of use cases built without one.</summary>
    public static AccountLocks Shared { get; } = new();

    /// <summary>The lock of <paramref name="work"/> for <paramref name="accountId"/> (created at first use).</summary>
    public SemaphoreSlim For(AccountId accountId, AccountWork work) => _locks.GetOrAdd((accountId, work), _ => new SemaphoreSlim(1, 1));
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

/// <summary>One lock per account and kind of work, held by the instance the use cases share.</summary>
public sealed class AccountLocksTests
{
    [Fact]
    public void Each_account_and_kind_of_work_has_its_own_lock()
    {
        var locks = new AccountLocks();
        var ada = AccountId.New();
        var sam = AccountId.New();

        Assert.Same(locks.For(ada, AccountWork.Mailbox), locks.For(ada, AccountWork.Mailbox));
        Assert.NotSame(locks.For(ada, AccountWork.Mailbox), locks.For(ada, AccountWork.Outbox));
        Assert.NotSame(locks.For(ada, AccountWork.Mailbox), locks.For(sam, AccountWork.Mailbox));
        Assert.NotSame(locks.For(ada, AccountWork.Mailbox), new AccountLocks().For(ada, AccountWork.Mailbox));
        Assert.Equal(1, locks.For(ada, AccountWork.Operations).CurrentCount);
    }
}

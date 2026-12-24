// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Mail;

/// <summary>
/// The inbox of each account as the last synchronization of this process found it: a watch that begins compares it with
/// the server, so that a message which arrived in between is noticed at once.
/// </summary>
public sealed class InboxMarks
{
    private readonly ConcurrentDictionary<AccountId, InboxMark> _read = new();

    /// <summary>The inbox as last read; null when it was not read yet.</summary>
    public InboxMark? Read(AccountId accountId) => _read.GetValueOrDefault(accountId);

    /// <summary>A synchronization found messages in the inbox that none had read before.</summary>
    public event EventHandler<AccountId>? Moved;

    public void Set(AccountId accountId, InboxMark mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        var former = Read(accountId);
        _read[accountId] = mark;
        if (former is not null && (former.UidValidity != mark.UidValidity || mark.UidNext > former.UidNext))
        {
            Moved?.Invoke(this, accountId);
        }
    }
}

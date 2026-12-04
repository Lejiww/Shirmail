// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Accounts;

/// <summary>Stable local identifier of a mail account.</summary>
public readonly record struct AccountId(Guid Value)
{
    public static AccountId New() => new(Guid.NewGuid());

    public override string ToString() => Value.ToString("N");
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Accounts;

public enum ServerRole
{
    Account,
    Incoming,
    Outgoing,
}

public enum AccountField
{
    DisplayName,
    EmailAddress,
    UserName,
    Password,
    Host,
    Port,
    Security,
    Certificate,
}

/// <summary>A validation failure expressed as codes; the presentation layer translates them.</summary>
public readonly record struct AccountValidationError(ServerRole Role, AccountField Field);

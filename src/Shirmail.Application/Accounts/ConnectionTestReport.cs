// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Accounts;

/// <summary>Outcome of <see cref="TestAccountConnection"/>.</summary>
public sealed record ConnectionTestReport(
    IReadOnlyList<AccountValidationError> ValidationErrors,
    ProbeResult? Incoming,
    ProbeResult? Outgoing)
{
    public bool IsValid => ValidationErrors.Count == 0;

    public bool Succeeded => IsValid && Incoming?.Succeeded == true && Outgoing?.Succeeded == true;

    public static ConnectionTestReport Invalid(IReadOnlyList<AccountValidationError> errors) => new(errors, null, null);
}

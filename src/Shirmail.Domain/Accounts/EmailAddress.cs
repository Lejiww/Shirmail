// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net.Mail;

namespace Shirmail.Domain.Accounts;

/// <summary>Syntactically valid single mailbox address (no display name).</summary>
public sealed record EmailAddress
{
    private EmailAddress(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? input, out EmailAddress? address)
    {
        address = null;
        var candidate = input?.Trim();
        if (string.IsNullOrEmpty(candidate) || candidate.Length > 254)
        {
            return false;
        }

        try
        {
            var parsed = new MailAddress(candidate);
            if (!string.Equals(parsed.Address, candidate, StringComparison.Ordinal)
                || !string.IsNullOrEmpty(parsed.DisplayName)
                || !parsed.Host.Contains('.', StringComparison.Ordinal))
            {
                return false;
            }

            address = new EmailAddress(parsed.Address);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public override string ToString() => Value;
}

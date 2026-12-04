// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Contacts;

/// <summary>
/// A contact card kept on this computer: one per address (compared without case), with the name to show and
/// what the user noted about the person. Id 0 for a card not saved yet.
/// </summary>
public sealed record Contact(long Id, string Email, string Name, string Company, string Phone, string Notes, DateTimeOffset UpdatedAt)
{
    /// <summary>Longest text kept in a field (notes: <see cref="MaxNotesLength"/>).</summary>
    public const int MaxFieldLength = 256;

    public const int MaxNotesLength = 4000;

    /// <summary>The card with its fields trimmed and cut to their length.</summary>
    public Contact Normalized() => this with
    {
        Email = Cut(Email, MaxFieldLength),
        Name = Cut(Name, MaxFieldLength),
        Company = Cut(Company, MaxFieldLength),
        Phone = Cut(Phone, MaxFieldLength),
        Notes = Cut(Notes, MaxNotesLength),
    };

    private static string Cut(string? text, int length)
    {
        var trimmed = (text ?? string.Empty).Trim();
        return trimmed.Length <= length ? trimmed : trimmed[..length].TrimEnd();
    }
}

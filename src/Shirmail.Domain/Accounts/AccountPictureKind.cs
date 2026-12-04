// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Domain.Accounts;

/// <summary>
/// What stands for an account in front of its name. When the image chosen is missing,
/// the next one is shown: account photo, then the icon of the domain, then the letter.
/// </summary>
public enum AccountPictureKind
{
    /// <summary>The picture of the account at its provider (Google, Microsoft, or Gravatar when allowed).</summary>
    AccountPhoto = 0,

    /// <summary>The icon of the website of the address's domain.</summary>
    DomainIcon = 1,

    /// <summary>An image chosen on this computer and cropped by the user.</summary>
    CustomImage = 2,

    /// <summary>The initial on the account's colour.</summary>
    Letter = 3,
}

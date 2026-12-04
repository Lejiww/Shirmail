// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A person offered under a recipient field.</summary>
public sealed record RecipientSuggestionItem(MailboxAddress Address)
{
    public string Name => string.IsNullOrWhiteSpace(Address.Name) ? Address.Address : Address.Name;

    /// <summary>The address, shown under the name (empty when there is no name).</summary>
    public string Detail => string.IsNullOrWhiteSpace(Address.Name) ? string.Empty : Address.Address;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>What a screen reader announces: name and address.</summary>
    public string AccessibleName => HasDetail && Localization.Localizer.Current is { } localizer ? DisplayText.List(localizer, Name, Detail) : Name;
}

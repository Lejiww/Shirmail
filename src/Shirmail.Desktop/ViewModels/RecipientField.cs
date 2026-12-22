// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A person offered under a recipient field.</summary>
public sealed record RecipientSuggestionItem(MailboxAddress Address, string? ContactName = null)
{
    /// <summary>The name saved in the contacts of the device (shown only: the message leaves without it), else the person's own.</summary>
    public string Name => ContactName ?? Address.Label;

    /// <summary>The address, shown under the name (empty when there is no name).</summary>
    public string Detail => Name == Address.Address ? string.Empty : Address.Address;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>What a screen reader announces: name and address.</summary>
    public string AccessibleName => HasDetail && Localization.Localizer.Current is { } localizer ? DisplayText.List(localizer, Name, Detail) : Name;
}

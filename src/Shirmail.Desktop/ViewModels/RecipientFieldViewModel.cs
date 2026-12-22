// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Contacts;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Contacts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// A recipient field (To, Cc, Bcc) as chips: each recipient is one chip, whatever its name holds (a comma
/// included), and the one being typed stays text until a separator, Enter, a suggestion or leaving the field
/// makes it a chip. <see cref="Text"/> is the field as one RFC 5322 list (names quoted when needed).
/// </summary>
public sealed partial class RecipientFieldViewModel : ObservableObject
{
    private bool _committing;

    /// <param name="localizer">The language of the interface.</param>
    /// <param name="contacts">The contact cards of Shirmail (null: none).</param>
    /// <param name="savedName">The name an address is saved under in the contacts of the device, to show it (null: none).</param>
    public RecipientFieldViewModel(Localizer localizer, ContactBook? contacts, Func<string, string?>? savedName = null)
    {
        Localizer = localizer;
        Contacts = contacts;
        SavedName = savedName;
    }

    internal Func<string, string?>? SavedName { get; }

    internal Localizer Localizer { get; }

    internal ContactBook? Contacts { get; }

    /// <summary>The field changed (a chip added, removed or renamed, or text typed).</summary>
    public event EventHandler? Changed;

    /// <summary>A chip was given back to the text being typed: the view puts the caret at its end.</summary>
    public event EventHandler? EditRequested;

    /// <summary>The address of a chip was copied: the message editor says so.</summary>
    public event EventHandler<string>? CopyRequested;

    public ObservableCollection<RecipientChipViewModel> Chips { get; } = [];

    /// <summary>The recipient being typed, not a chip yet.</summary>
    [ObservableProperty]
    public partial string Typed { get; set; } = string.Empty;

    public bool IsEmpty => Chips.Count == 0 && Typed.Length == 0;

    /// <summary>The recipients as one list: "\"Last, First\" &lt;a@example.org&gt;, b@example.org, typed".</summary>
    public string Text => string.Join(", ", Chips.Select(c => c.Formatted).Append(Typed.Trim()).Where(t => t.Length > 0));

    /// <summary>The addresses of the valid chips (suggestions leave them out).</summary>
    public IReadOnlyList<string> Addresses => [.. Chips.Where(c => c.Address is not null).Select(c => c.Address!.Address)];

    /// <summary>The field filled from a list (a reply, a draft, a fix): one chip per recipient, nothing typed.</summary>
    public void Load(string? text)
    {
        _committing = true;
        try
        {
            Chips.Clear();
            foreach (var piece in ComposeRules.SplitPastedRecipients(text))
            {
                Chips.Add(new RecipientChipViewModel(this, piece));
            }

            Typed = string.Empty;
        }
        finally
        {
            _committing = false;
        }

        OnPropertyChanged(nameof(IsEmpty));
        // Written another way (a name with a comma but no quotes): the list is given back as it will be sent.
        if (!string.Equals(Text, (text ?? string.Empty).Trim(), StringComparison.Ordinal))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Everything typed becomes chips (leaving the field, Enter, Send).</summary>
    public void Commit()
    {
        if (Typed.Trim().Length > 0)
        {
            Take(ComposeRules.SplitPastedRecipients(Typed), string.Empty);
        }
    }

    /// <summary>A suggestion chosen: it replaces what was typed.</summary>
    public void Add(MailboxAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        Take([ComposeRules.FormatRecipient(address)], string.Empty);
    }

    public void Remove(RecipientChipViewModel chip)
    {
        if (Chips.Remove(chip))
        {
            Raise();
        }
    }

    /// <summary>The chip goes back to text, to be corrected; what was being typed becomes a chip first.</summary>
    public void Edit(RecipientChipViewModel chip)
    {
        ArgumentNullException.ThrowIfNull(chip);
        Commit();
        var index = Chips.IndexOf(chip);
        if (index < 0)
        {
            return;
        }

        _committing = true;
        try
        {
            Chips.RemoveAt(index);
            Typed = chip.Formatted;
        }
        finally
        {
            _committing = false;
        }

        Raise();
        EditRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Backspace in an empty text: the first press marks the last chip, the second removes it (as Outlook and
    /// Gmail do), so that a chip never goes by accident.
    /// </summary>
    public void BackspaceOnEmpty()
    {
        if (Chips.Count == 0)
        {
            return;
        }

        var last = Chips[^1];
        if (last.IsSelected)
        {
            Remove(last);
        }
        else
        {
            ClearSelection();
            last.IsSelected = true;
        }
    }

    public void ClearSelection()
    {
        foreach (var chip in Chips.Where(c => c.IsSelected))
        {
            chip.IsSelected = false;
        }
    }

    internal void Copy(RecipientChipViewModel chip) => CopyRequested?.Invoke(this, chip.Email);

    internal void Renamed() => Raise();

    // A separator typed (or a list pasted) turns the finished recipients into chips; "Name <address>" closed by
    // its ">" is finished too. The rest stays text.
    partial void OnTypedChanged(string value)
    {
        if (_committing)
        {
            return;
        }

        ClearSelection();
        var pieces = ComposeRules.SplitPastedRecipients(value);
        var finished = EndsWithSeparator(value) || (pieces.Count > 0 && pieces[^1].EndsWith('>') && ComposeRules.TryParseRecipient(pieces[^1], out _));
        if (finished && pieces.Count > 0)
        {
            Take(pieces, string.Empty);
        }
        else if (pieces.Count > 1)
        {
            Take(pieces.Take(pieces.Count - 1), pieces[^1]);
        }
        else
        {
            Raise();
        }
    }

    private void Take(IEnumerable<string> pieces, string rest)
    {
        _committing = true;
        try
        {
            foreach (var piece in pieces)
            {
                var chip = new RecipientChipViewModel(this, piece);
                if (chip.Address is null || !Chips.Any(c => c.Address?.Address.Equals(chip.Address.Address, StringComparison.OrdinalIgnoreCase) == true))
                {
                    Chips.Add(chip);
                }
            }

            Typed = rest;
        }
        finally
        {
            _committing = false;
        }

        Raise();
    }

    private void Raise()
    {
        OnPropertyChanged(nameof(IsEmpty));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The text ends with , or ; outside quotes and angle brackets.</summary>
    internal static bool EndsWithSeparator(string text)
    {
        var trimmed = text.TrimEnd();
        if (trimmed.Length == 0 || trimmed[^1] is not (',' or ';'))
        {
            return false;
        }

        var inQuotes = false;
        var inAngle = false;
        for (var i = 0; i < trimmed.Length - 1; i++)
        {
            switch (trimmed[i])
            {
                case '\\' when inQuotes:
                    i++;
                    break;
                case '"':
                    inQuotes = !inQuotes;
                    break;
                case '<' when !inQuotes:
                    inAngle = true;
                    break;
                case '>' when !inQuotes:
                    inAngle = false;
                    break;
            }
        }

        return !inQuotes && !inAngle;
    }
}

/// <summary>
/// One recipient of a field. Pressing it opens its panel: who it is, copy, edit, remove, and its contact card
/// (created or changed in place, kept on this computer).
/// </summary>
public sealed partial class RecipientChipViewModel : ObservableObject
{
    private readonly RecipientFieldViewModel _field;

    internal RecipientChipViewModel(RecipientFieldViewModel field, string text)
    {
        _field = field;
        Text = text.Trim();
        Address = ComposeRules.TryParseRecipient(Text, out var address) ? address : null;
    }

    /// <summary>The recipient as written.</summary>
    public string Text { get; }

    /// <summary>The address, or null when the text is not one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(HasName), nameof(Initial), nameof(Formatted), nameof(ToolTip), nameof(AccessibleName))]
    public partial MailboxAddress? Address { get; private set; }

    public bool IsValid => Address is not null;

    /// <summary>Marked by a first Backspace: a second one removes it.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>What the chip shows. The name saved in the contacts of the device stays on it: <see cref="Formatted"/> is what is sent.</summary>
    public string Label => Address is { } address ? _field.SavedName?.Invoke(address.Address) ?? address.Label : Text;

    public string Email => Address?.Address ?? Text;

    public bool HasName => IsValid && Label != Email;

    public string Initial => Services.DisplayFormat.Initial(Label, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The recipient in a list, its name quoted when needed.</summary>
    public string Formatted => Address is { } address ? ComposeRules.FormatRecipient(address) : Text;

    public string ToolTip => HasName ? $"{Label} <{Email}>" : Email;

    public string AccessibleName => IsValid
        ? _field.Localizer.Format("recipient.chip", ("recipient", ToolTip))
        : _field.Localizer.Format("recipient.chip.invalid", ("recipient", Text));

    // The contact card, read when the panel opens.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContact), nameof(Company), nameof(HasCompany), nameof(Phone), nameof(HasPhone), nameof(ContactActionLabel))]
    public partial Contact? Contact { get; private set; }

    public bool HasContact => Contact is not null;

    public bool CanHaveContact => IsValid && _field.Contacts is not null;

    public string Company => Contact?.Company ?? string.Empty;

    public bool HasCompany => Company.Length > 0;

    public string Phone => Contact?.Phone ?? string.Empty;

    public bool HasPhone => Phone.Length > 0;

    public string ContactActionLabel => _field.Localizer[HasContact ? "recipient.contact.edit" : "recipient.contact.add"];

    /// <summary>The panel shows the card form instead of the actions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShowingActions))]
    public partial bool IsEditingContact { get; set; }

    public bool IsShowingActions => !IsEditingContact;

    [ObservableProperty]
    public partial string CardName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CardCompany { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CardPhone { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CardNotes { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCardError))]
    public partial string CardError { get; set; } = string.Empty;

    public bool HasCardError => CardError.Length > 0;

    /// <summary>The panel opened: the card of the address is read, and the actions shown.</summary>
    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        IsEditingContact = false;
        CardError = string.Empty;
        if (CanHaveContact)
        {
            Contact = await _field.Contacts!.FindAsync(Email, cancellationToken);
        }
    }

    /// <summary>An action of the panel was taken: the view closes it.</summary>
    public event EventHandler? PanelCloseRequested;

    [RelayCommand]
    private void Remove()
    {
        PanelCloseRequested?.Invoke(this, EventArgs.Empty);
        _field.Remove(this);
    }

    [RelayCommand]
    private void Edit()
    {
        PanelCloseRequested?.Invoke(this, EventArgs.Empty);
        _field.Edit(this);
    }

    [RelayCommand]
    private void Copy()
    {
        PanelCloseRequested?.Invoke(this, EventArgs.Empty);
        _field.Copy(this);
    }

    [RelayCommand]
    private void StartContact()
    {
        CardName = Contact?.Name is { Length: > 0 } name ? name : Address?.Name ?? string.Empty;
        CardCompany = Contact?.Company ?? string.Empty;
        CardPhone = Contact?.Phone ?? string.Empty;
        CardNotes = Contact?.Notes ?? string.Empty;
        CardError = string.Empty;
        IsEditingContact = true;
    }

    [RelayCommand]
    private void CancelContact()
    {
        CardError = string.Empty;
        IsEditingContact = false;
    }

    /// <summary>Saves the card; its name becomes the recipient's name in this message.</summary>
    [RelayCommand]
    private async Task SaveContactAsync()
    {
        if (_field.Contacts is not { } contacts || Address is not { } address)
        {
            return;
        }

        var card = new Contact(Contact?.Id ?? 0, address.Address, CardName, CardCompany, CardPhone, CardNotes, default);
        var result = await contacts.SaveAsync(card, CancellationToken.None);
        if (result.Problem != ContactProblem.None)
        {
            CardError = _field.Localizer[$"recipient.contact.error.{result.Problem}"];
            return;
        }

        Contact = result.Contact;
        IsEditingContact = false;
        var name = result.Contact!.Name;
        if (name.Length > 0 && !string.Equals(name, address.Name, StringComparison.Ordinal))
        {
            Address = address with { Name = name };
            _field.Renamed();
        }
    }

    [RelayCommand]
    private async Task DeleteContactAsync()
    {
        if (_field.Contacts is not { } contacts || Contact is not { } contact)
        {
            return;
        }

        await contacts.DeleteAsync(contact.Id, CancellationToken.None);
        Contact = null;
        IsEditingContact = false;
    }
}

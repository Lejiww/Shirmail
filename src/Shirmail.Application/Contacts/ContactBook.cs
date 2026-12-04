// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;
using Shirmail.Domain.Contacts;

namespace Shirmail.Application.Contacts;

/// <summary>Contact cards on this computer.</summary>
public interface IContactStore
{
    /// <summary>The card of an address (compared without case), or null.</summary>
    Task<Contact?> FindAsync(string email, CancellationToken cancellationToken);

    Task<IReadOnlyList<Contact>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Saves a card: a new one (Id 0) is added, an existing one replaced.</summary>
    Task<Contact> SaveAsync(Contact contact, CancellationToken cancellationToken);

    Task DeleteAsync(long id, CancellationToken cancellationToken);
}

public enum ContactProblem
{
    None,

    /// <summary>The address is not an e-mail address.</summary>
    InvalidEmail,

    /// <summary>Another card already has this address.</summary>
    DuplicateEmail,
}

public sealed record ContactResult(ContactProblem Problem, Contact? Contact);

/// <summary>
/// Use case: the contact cards, created and changed from a recipient of a message. Nothing leaves this computer.
/// <see cref="Changed"/> is raised after every change, so that suggestions follow.
/// </summary>
public sealed class ContactBook
{
    private readonly IContactStore _store;
    private readonly TimeProvider _time;

    public ContactBook(IContactStore store, TimeProvider? time = null)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
    }

    public event EventHandler? Changed;

    public Task<Contact?> FindAsync(string email, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(email) ? Task.FromResult<Contact?>(null) : _store.FindAsync(email.Trim(), cancellationToken);

    public Task<IReadOnlyList<Contact>> ListAsync(CancellationToken cancellationToken) => _store.ListAsync(cancellationToken);

    /// <summary>Creates or changes a card; the address must be valid and belong to no other card.</summary>
    public async Task<ContactResult> SaveAsync(Contact contact, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contact);
        var card = contact.Normalized();
        if (!EmailAddress.TryParse(card.Email, out var email))
        {
            return new ContactResult(ContactProblem.InvalidEmail, null);
        }

        card = card with { Email = email!.Value, UpdatedAt = _time.GetUtcNow() };
        if (await _store.FindAsync(card.Email, cancellationToken).ConfigureAwait(false) is { } existing && existing.Id != card.Id)
        {
            if (card.Id != 0)
            {
                return new ContactResult(ContactProblem.DuplicateEmail, existing);
            }

            card = card with { Id = existing.Id }; // a second "Add" for the same address completes its card
        }

        var saved = await _store.SaveAsync(card, cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return new ContactResult(ContactProblem.None, saved);
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken)
    {
        await _store.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

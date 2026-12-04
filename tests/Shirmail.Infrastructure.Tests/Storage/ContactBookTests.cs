// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Compose;
using Shirmail.Application.Contacts;
using Shirmail.Domain.Contacts;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Contact cards on this computer: one per address, checked, and suggested first under their name.</summary>
public sealed class ContactBookTests : IAsyncDisposable
{
    private const string Anna = "Muller-Klein, Anna - ACME";
    private readonly TempDatabase _db = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private static Contact Card(string email, string name = "", long id = 0) => new(id, email, name, string.Empty, string.Empty, string.Empty, default);

    [Fact]
    public async Task A_card_is_saved_found_without_case_changed_and_deleted()
    {
        var book = new ContactBook(new SqliteContactStore(_db.Database));
        var changes = 0;
        book.Changed += (_, _) => changes++;

        var saved = await book.SaveAsync(Card(" Anna.MK@Acme.example ", $"  {Anna} ") with { Company = "ACME", Notes = new string('n', 5000) }, Ct);
        Assert.Equal(ContactProblem.None, saved.Problem);
        var card = saved.Contact!;
        Assert.True(card.Id > 0);
        Assert.Equal(Anna, card.Name);
        Assert.Equal(Contact.MaxNotesLength, card.Notes.Length);

        var found = await book.FindAsync("anna.mk@acme.example", Ct);
        Assert.Equal((card.Id, "ACME"), (found!.Id, found.Company));

        // A second "Add" for the same address completes the same card.
        var again = await book.SaveAsync(Card("anna.mk@acme.example", Anna) with { Phone = "+33 1 23 45 67 89" }, Ct);
        Assert.Equal(card.Id, again.Contact!.Id);
        Assert.Single(await book.ListAsync(Ct));

        // Checked: a bad address, or the address of another card.
        Assert.Equal(ContactProblem.InvalidEmail, (await book.SaveAsync(Card("not an address"), Ct)).Problem);
        var bob = (await book.SaveAsync(Card("bob@example.org", "Bob"), Ct)).Contact!;
        Assert.Equal(ContactProblem.DuplicateEmail, (await book.SaveAsync(bob with { Email = "ANNA.MK@acme.example" }, Ct)).Problem);

        await book.DeleteAsync(bob.Id, Ct);
        Assert.Null(await book.FindAsync("bob@example.org", Ct));
        Assert.Equal(4, changes);
    }

    [Fact]
    public async Task Cards_are_suggested_first_under_their_name_and_at_once()
    {
        var account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(account, Ct);
        var book = new ContactBook(new SqliteContactStore(_db.Database));
        var suggestions = new RecipientSuggestions(_db.Mail, _db.Accounts, contacts: book);
        Assert.Empty(await suggestions.SuggestAsync("anna", [], Ct));

        await book.SaveAsync(Card("anna.mk@acme.example", Anna), Ct);

        var found = Assert.Single(await suggestions.SuggestAsync("anna", [], Ct));
        Assert.Equal(Anna, found.Name);
        Assert.Equal("anna.mk@acme.example", (await suggestions.SuggestAsync("acme", [], Ct))[0].Address);
        Assert.Empty(await suggestions.SuggestAsync("anna", ["ANNA.MK@acme.example"], Ct));
    }
}

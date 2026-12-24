// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

public sealed class SearchTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;
    private MailAccess _access = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        _access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        _server["INBOX"].Add("Devis site internet", body: "Refonte du site vitrine");
        _server["INBOX"].Add("Facture octobre", body: "Merci pour l'envoi", flags: MessageMarks.Seen);
        _server["INBOX"].Add("Réunion équipe", body: "Ordre du jour", flags: MessageMarks.Flagged);
        _server["Clients"].Add("Devis logo", body: "Création graphique");
        _server["INBOX"].Add("Visite chantier", body: "La lamaison du maçon est certifiée", flags: MessageMarks.Seen, from: "paul.martin@webmail.test");
        var sync = new SynchronizeAccount(_access, _db.Mail, new OperationProcessor(_access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance), NullLogger<SynchronizeAccount>.Instance);
        await sync.ExecuteAsync(_account.Id, null, Ct);
        var clients = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Path == "Clients");
        await sync.ExecuteAsync(_account.Id, clients.Id, Ct);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private Task<IReadOnlyList<MessageSummary>> Search(string text, bool unread = false, bool flagged = false, FolderId? folder = null) =>
        new SqliteMessageSearch(_db.Database, _db.Mail).SearchAsync(new SearchQuery(_account.Id, text, unread, flagged, false, folder), Ct);

    [Fact]
    public async Task Words_match_by_prefix_across_folders()
    {
        Assert.Equal(["Devis logo", "Devis site internet"], (await Search("dev")).Select(m => m.Subject).Order());
        Assert.Equal(["Devis site internet"], (await Search("devis site")).Select(m => m.Subject));
    }

    [Fact]
    public async Task A_person_is_found_by_the_name_saved_in_the_contacts_of_the_device()
    {
        using var names = new Shirmail.Application.Contacts.ContactNames(new FixedContacts(new Shirmail.Application.Contacts.DeviceContact("paul.martin@webmail.test", "Plombier d'urgence")), NullLogger<Shirmail.Application.Contacts.ContactNames>.Instance) { IsWanted = true };
        await names.WhenLoadedAsync(Ct);
        var search = new SearchMessages(new SqliteMessageSearch(_db.Database, _db.Mail), names);

        async Task<IEnumerable<string>> Subjects(string text) =>
            (await search.ExecuteAsync(new SearchQuery(_account.Id, text, false, false, false, null), Ct)).Select(m => m.Subject);

        Assert.Equal(["Visite chantier"], await Subjects("plomb"));
        Assert.Equal(["Visite chantier"], await Subjects("from:plombier"));
        Assert.Equal(["Visite chantier"], await Subjects("urgence certifiée"));
        Assert.Empty(await Subjects("to:plombier"));
        Assert.Empty(await Subjects("subject:plombier"));
        // Excluded, his messages go; the others stay.
        Assert.Equal(["Devis logo", "Devis site internet", "Facture octobre", "Réunion équipe"], (await Subjects("-plombier sender")).Order());
        // The name of the messages still finds them.
        Assert.Equal(["Visite chantier"], await Subjects("paul.martin"));

        names.IsWanted = false;
        Assert.Empty(await Subjects("plombier"));
    }

    [Fact]
    public async Task Search_ignores_accents_and_case()
    {
        Assert.Equal(["Réunion équipe"], (await Search("REUNION EQUIPE")).Select(m => m.Subject));
    }

    [Fact]
    public async Task Sender_and_preview_are_searchable()
    {
        Assert.Equal(4, (await Search("sender@example.org")).Count);
        Assert.Equal(["Facture octobre"], (await Search("merci")).Select(m => m.Subject));
    }

    [Fact]
    public async Task Body_becomes_searchable_once_downloaded()
    {
        var target = (await Search("devis site")).Single();
        await _db.Mail.SaveContentAsync(new MessageContent(target.Key, "Le budget prévisionnel est joint.", false, [], []), Ct);
        Assert.Equal(["Devis site internet"], (await Search("previsionnel")).Select(m => m.Subject));
    }

    [Fact]
    public async Task Filters_restrict_results()
    {
        Assert.Equal(["Devis logo", "Devis site internet", "Réunion équipe"], (await Search(string.Empty, unread: true)).Select(m => m.Subject).Order());
        Assert.Equal(["Réunion équipe"], (await Search(string.Empty, flagged: true)).Select(m => m.Subject));
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        Assert.Equal(["Devis site internet"], (await Search("devis", folder: inbox.Id)).Select(m => m.Subject));
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("devis OR facture")]
    [InlineData("subject:devis")]
    [InlineData("NEAR(devis facture)")]
    [InlineData("*")]
    [InlineData("a\"b\"c")]
    [InlineData("-from:\"")]
    [InlineData("*(*")]
    [InlineData("ma*\"son")]
    [InlineData("-")]
    [InlineData("from:")]
    public async Task Query_syntax_in_user_input_is_treated_as_plain_text(string input)
    {
        var results = await Search(input); // must never throw an FTS syntax error
        Assert.DoesNotContain(results, m => m.Subject == "Facture octobre" && input.Contains("OR", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Removed_messages_leave_the_index()
    {
        var target = (await Search("facture")).Single();
        await _db.Mail.RemoveLocallyAsync([target.Key], Ct);
        Assert.Empty(await Search("facture"));
    }

    [Fact]
    public async Task Fields_restrict_a_term_to_the_sender_recipients_or_subject()
    {
        Assert.Equal(["Visite chantier"], (await Search("from:paul")).Select(m => m.Subject));
        Assert.Equal(["Visite chantier"], (await Search("from:paul.martin@webmail.test")).Select(m => m.Subject));
        Assert.Equal(4, (await Search("from:sender@example.org")).Count);
        Assert.Equal(5, (await Search("to:ada")).Count);
        Assert.Empty(await Search("to:paul"));
        Assert.Equal(["Devis logo", "Devis site internet"], (await Search("subject:devis")).Select(m => m.Subject).Order());
        Assert.Empty(await Search("subject:lamaison"));
        Assert.Equal(["Visite chantier"], (await Search("FROM: paul")).Select(m => m.Subject));
    }

    [Fact]
    public async Task Recipients_are_indexed_as_names_and_addresses_not_as_json()
    {
        // The JSON of the recipients had keys and brackets; only names and addresses are words now.
        Assert.Empty(await Search("to:address"));
        Assert.Empty(await Search("to:null"));
    }

    [Fact]
    public async Task Cc_is_searchable_once_the_message_is_downloaded()
    {
        var target = (await Search("devis site")).Single();
        Assert.Empty(await Search("cc:anne"));

        await _db.Mail.SaveContentAsync(new MessageContent(target.Key, "Texte.", false, [new MailboxAddress("Anne Dupont", "anne.dupont@example.org")], []), Ct);

        Assert.Equal(["Devis site internet"], (await Search("cc:anne")).Select(m => m.Subject));
        Assert.Equal(["Devis site internet"], (await Search("cc:dupont@example.org")).Select(m => m.Subject));
        Assert.Empty(await Search("from:anne"));
    }

    [Fact]
    public async Task A_minus_excludes_a_word_or_a_field()
    {
        Assert.Equal(["Devis site internet"], (await Search("devis -logo")).Select(m => m.Subject));
        Assert.Equal(4, (await Search("-from:paul")).Count);
        Assert.DoesNotContain(await Search("-devis"), m => m.Subject.StartsWith("Devis", StringComparison.Ordinal));
        Assert.Equal(3, (await Search("-devis")).Count);
    }

    [Theory]
    [InlineData("cert*", "Visite chantier")]
    [InlineData("*maison", "Visite chantier")]
    [InlineData("ma*on", "Visite chantier")]
    [InlineData("*eunio*", "Réunion équipe")]
    [InlineData("r?union", "Réunion équipe")]
    [InlineData("from:*@webmail.test", "Visite chantier")]
    [InlineData("subject:*quipe", "Réunion équipe")]
    public async Task Wildcards_match_words_starting_ending_or_containing(string input, string expected) =>
        Assert.Equal([expected], (await Search(input)).Select(m => m.Subject));

    [Fact]
    public async Task Wildcards_find_every_matching_word_and_nothing_when_none_matches()
    {
        // "ma*on" stands for "macon" (maçon, accents ignored), not "lamaison", which does not start with "ma".
        Assert.Single(await Search("ma*on"));
        Assert.Empty(await Search("*zzz"));
        Assert.Empty(await Search("devis *zzz"));
        Assert.Equal(5, (await Search("-*zzz")).Count);
    }

    [Fact]
    public async Task Quotes_search_an_exact_phrase()
    {
        Assert.Equal(["Devis site internet"], (await Search("\"devis site\"")).Select(m => m.Subject));
        Assert.Empty(await Search("\"site devis\""));
        Assert.Equal(["Visite chantier"], (await Search("from:\"Sender\" lamaison")).Select(m => m.Subject));
    }

    [Fact]
    public void Words_are_folded_as_the_index_stores_them()
    {
        Assert.Equal(["paul", "martin", "webmail", "test"], SqliteMessageSearch.Words("Paul.Martin@WEBMAIL.test"));
        Assert.Equal(["*macon"], SqliteMessageSearch.Words("*Maçon"));
        Assert.Empty(SqliteMessageSearch.Words("*@*"));

        // An emoji, whole or cut in half, separates words: it never stops the search.
        Assert.Equal(["noel", "fete"], SqliteMessageSearch.Words("Noël \U0001F384 fête"));
        Assert.Equal(["noel", "fete"], SqliteMessageSearch.Words("Noël \uD83C fête \uFFFF"));
        Assert.Equal("\"a\"\"b c\"*", SqliteMessageSearch.Phrase(["a\"b", "c"], prefix: true));
    }
}

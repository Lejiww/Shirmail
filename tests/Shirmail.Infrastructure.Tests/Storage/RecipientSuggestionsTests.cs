// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Recipients suggested from the local cache: people one writes to first, no accents needed, never oneself.</summary>
public sealed class RecipientSuggestionsTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly MailboxAddress Jean = new("Jean Lefèvre", "jean.lefevre@example.org");
    private static readonly MailboxAddress Jeanne = new("Jeanne Martin", "jeanne@example.org");
    private static readonly MailboxAddress Newsletter = new(null, "news@shop.example");

    private readonly TempDatabase _db = new();
    private Account _account = null!;
    private MailFolder _inbox = null!;
    private MailFolder _sent = null!;
    private uint _uid;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MailboxAddress Me => new("Ada", _account.EmailAddress);

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var folders = await _db.Mail.SaveFoldersAsync(
            _account.Id,
            [new RemoteFolder("INBOX", "INBOX", '/', SpecialFolder.Inbox, true), new RemoteFolder("Sent", "Sent", '/', SpecialFolder.Sent, true)],
            Ct);
        _inbox = folders.Single(f => f.Role == SpecialFolder.Inbox);
        _sent = folders.Single(f => f.Role == SpecialFolder.Sent);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private Task StoreAsync(MailFolder folder, MailboxAddress from, params MailboxAddress[] to)
    {
        var message = new RemoteMessage(++_uid, "Subject " + _uid, from, to, Start.AddHours(_uid), "preview", MessageMarks.Seen, false, 100, $"<{_uid}@test>");
        return _db.Mail.ApplySyncAsync(new FolderSyncBatch(folder.Id, new FolderStatus(1, _uid + 1, 1, 0, 0), [message], null), Ct);
    }

    private RecipientSuggestions Suggestions() => new(_db.Mail, _db.Accounts);

    [Fact]
    public async Task A_caller_that_gives_up_does_not_cancel_the_list_for_the_others()
    {
        await StoreAsync(_inbox, Jeanne, Me);
        var suggestions = Suggestions();
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var first = suggestions.SuggestAsync("jea", [], giveUp.Token);
        var second = suggestions.SuggestAsync("jea", [], Ct);
        await giveUp.CancelAsync();

        Assert.Equal([Jeanne], await second);
        await Task.WhenAny(first);
        Assert.False(first.IsFaulted); // given up (cancelled), or answered before
    }

    [Fact]
    public async Task People_one_writes_to_come_first_and_matching_ignores_case_and_accents()
    {
        // Jeanne wrote three times; Jean was written to twice (worth six).
        await StoreAsync(_inbox, Jeanne, Me);
        await StoreAsync(_inbox, Jeanne, Me);
        await StoreAsync(_inbox, Jeanne, Me);
        await StoreAsync(_sent, Me, Jean);
        await StoreAsync(_sent, Me, Jean, Jeanne);
        await StoreAsync(_inbox, Newsletter, Me);

        var suggestions = Suggestions();
        Assert.Equal([Jean.Address, Jeanne.Address], (await suggestions.SuggestAsync("JEAN", [], Ct)).Select(a => a.Address));
        Assert.Equal("Jean Lefèvre", (await suggestions.SuggestAsync("lefe", [], Ct)).Single().Name);
        Assert.Equal(Newsletter.Address, (await suggestions.SuggestAsync("news", [], Ct)).Single().Address);
        Assert.Equal([Jeanne.Address], (await suggestions.SuggestAsync("mart", [], Ct)).Select(a => a.Address));
    }

    [Fact]
    public async Task Oneself_and_recipients_already_in_the_field_are_not_offered()
    {
        await StoreAsync(_inbox, Jean, Me);
        await StoreAsync(_inbox, Jeanne, Me);
        await StoreAsync(_sent, Me, Me);

        var suggestions = Suggestions();
        Assert.Empty(await suggestions.SuggestAsync(_account.EmailAddress[..3], [], Ct));
        Assert.Equal([Jeanne.Address], (await suggestions.SuggestAsync("jean", [Jean.Address.ToUpperInvariant()], Ct)).Select(a => a.Address));
        Assert.Empty(await suggestions.SuggestAsync("  ", [], Ct));
    }

    [Fact]
    public async Task At_most_a_few_suggestions_are_shown()
    {
        for (var i = 0; i < RecipientSuggestions.MaxShown + 4; i++)
        {
            await StoreAsync(_inbox, new MailboxAddress($"Client {i}", $"client{i}@example.org"), Me);
        }

        Assert.Equal(RecipientSuggestions.MaxShown, (await Suggestions().SuggestAsync("client", [], Ct)).Count);
    }
}

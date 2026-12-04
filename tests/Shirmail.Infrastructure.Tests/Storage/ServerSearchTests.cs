// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Search on the server: messages older than the downloaded window are found, kept outside it, then searchable offline.</summary>
public sealed class ServerSearchTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;
    private SynchronizeAccount _sync = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server.AddFolder("Archive", SpecialFolder.Archive);
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        var processor = new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        _sync = new SynchronizeAccount(access, _db.Mail, processor, NullLogger<SynchronizeAccount>.Instance) { InitialWindowSize = 100 };

        // 120 messages: the 20 oldest stay on the server after the first pass (window of 100).
        var start = DateTimeOffset.UtcNow.AddDays(-200);
        for (var i = 1; i <= 120; i++)
        {
            _server["INBOX"].Add(i == 3 ? "Contrat Dupont" : $"Message {i}", start.AddDays(i), i == 3 ? "Signed contract attached" : "Body");
        }

        _server["Archive"].Add("Dupont invoice", start, "Old invoice for Dupont");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private Task<IReadOnlyList<MessageSummary>> LocalAsync(string text) =>
        new SqliteMessageSearch(_db.Database, _db.Mail).SearchAsync(new SearchQuery(_account.Id, text), Ct);

    private async Task<MailFolder> InboxAsync() => (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);

    [Fact]
    public async Task Old_messages_are_found_on_the_server_kept_outside_the_window_then_searchable_offline()
    {
        var inbox = await InboxAsync();
        var before = await _db.Mail.GetSyncStateAsync(inbox.Id, Ct);
        Assert.Empty(await LocalAsync("Dupont"));

        var (report, found, added) = await _sync.SearchServerAsync(_account.Id, new SearchQuery(_account.Id, "dupont"), null, Ct);
        Assert.Equal(SyncStatus.Success, report.Status);
        Assert.Equal(2, found);
        Assert.Equal(2, added);
        Assert.Contains(_server.Commands, c => c == "SEARCH TEXT dupont");

        // Found by the local search from now on, the body included once read; not in the folder list.
        Assert.Equal(["Contrat Dupont", "Dupont invoice"], (await LocalAsync("dupont")).Select(m => m.Subject).Order());
        Assert.Equal(100, (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 500, false, Ct)).Count);
        Assert.Equal(before, await _db.Mail.GetSyncStateAsync(inbox.Id, Ct));

        // Searched again: found, nothing new to download.
        Assert.Equal((2, 0), (await _sync.SearchServerAsync(_account.Id, new SearchQuery(_account.Id, "dupont"), null, Ct)) is var again ? (again.Found, again.Added) : default);

        // Scrolling down to it makes it an ordinary message of the folder, without a gap.
        var (_, loaded, _) = await _sync.LoadOlderAsync(_account.Id, inbox.Id, 50, Ct);
        Assert.Equal(20, loaded);
        var list = await _db.Mail.GetMessagesAsync(inbox.Id, 0, 500, false, Ct);
        Assert.Equal(120, list.Count);
        Assert.Contains(list, m => m.Subject == "Contrat Dupont");
    }

    [Fact]
    public async Task The_search_can_stay_in_one_folder_and_respects_the_filters()
    {
        var inbox = await InboxAsync();
        var (_, found, added) = await _sync.SearchServerAsync(_account.Id, new SearchQuery(_account.Id, "dupont"), inbox.Id, Ct);
        Assert.Equal((1, 1), (found, added));
        Assert.Equal(["Contrat Dupont"], (await LocalAsync("dupont")).Select(m => m.Subject));

        var unread = await _sync.SearchServerAsync(_account.Id, new SearchQuery(_account.Id, "message", FlaggedOnly: true), null, Ct);
        Assert.Equal(0, unread.Found);
        Assert.Equal((0, 0), (await _sync.SearchServerAsync(_account.Id, new SearchQuery(_account.Id, "  "), null, Ct)) is var empty ? (empty.Found, empty.Added) : default);
    }
}

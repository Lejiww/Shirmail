// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>The message contents kept on the device: measured per account, and removed for one account only.</summary>
public sealed class StoredContentTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;
    private Dictionary<string, MessageKey> _messages = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var inbox = _server["INBOX"];
        inbox.Add("First", from: "sam@example.org");
        inbox.Add("Second", from: "sam@example.org");
        inbox.Add("Invitation", from: "sam@example.org");
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        await new SynchronizeAccount(access, _db.Mail, new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance), NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
        var folder = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        _messages = (await _db.Mail.GetMessagesAsync(folder.Id, 0, 10, unreadOnly: false, Ct)).ToDictionary(m => m.Subject, m => m.Key);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task A_message_is_found_by_its_message_id_in_its_own_account_only()
    {
        var first = (await _db.Mail.GetMessageAsync(_messages["First"], Ct))!;
        var header = Assert.IsType<string>(first.MessageIdHeader);

        Assert.Equal(first.Key, (await _db.Mail.FindByMessageIdAsync(_account.Id, header, Ct))!.Key);
        Assert.Null(await _db.Mail.FindByMessageIdAsync(AccountId.New(), header, Ct));
        Assert.Null(await _db.Mail.FindByMessageIdAsync(_account.Id, "<nobody@example.org>", Ct));
    }

    [Fact]
    public async Task Nothing_kept_gives_no_line()
    {
        Assert.Empty(await _db.Mail.GetStoredContentAsync(Ct));
        Assert.Equal(0, await _db.Mail.RemoveStoredContentAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Contents_are_measured_in_bytes_then_removed_except_the_calendar_part_of_an_invitation()
    {
        await _db.Mail.SaveContentAsync(new MessageContent(_messages["First"], "héllo", true, [], [], "<p>héllo</p>"), Ct);
        await _db.Mail.SaveContentAsync(new MessageContent(_messages["Second"], new string('a', 5000), false, [], []), Ct);
        await _db.Mail.SaveContentAsync(new MessageContent(_messages["Invitation"], "You are invited", false, [], []) { Calendar = "BEGIN:VCALENDAR" }, Ct);

        var kept = Assert.Single(await _db.Mail.GetStoredContentAsync(Ct));
        Assert.Equal(_account.Id, kept.AccountId);
        Assert.Equal(3, kept.Messages);
        // "héllo" is six bytes, twice (text and markup, plus the tags), and the long text five thousand.
        Assert.InRange(kept.Bytes, 5000 + 6 + 13 + 15 + 15, 5200);

        // Another account frees nothing here.
        Assert.Equal(0, await _db.Mail.RemoveStoredContentAsync(AccountId.New(), Ct));
        Assert.Equal(2, await _db.Mail.RemoveStoredContentAsync(_account.Id, Ct));

        Assert.Null(await _db.Mail.GetContentAsync(_messages["First"], Ct));
        Assert.Null(await _db.Mail.GetContentAsync(_messages["Second"], Ct));
        Assert.Equal("BEGIN:VCALENDAR", (await _db.Mail.GetContentAsync(_messages["Invitation"], Ct))!.Calendar);
        Assert.Equal(1, Assert.Single(await _db.Mail.GetStoredContentAsync(Ct)).Messages);
        // The messages themselves stay listed.
        Assert.NotNull(await _db.Mail.GetMessageAsync(_messages["First"], Ct));
    }

    [Fact]
    public async Task The_use_case_lists_every_account_even_one_that_keeps_nothing()
    {
        var other = TempDatabase.NewAccount() with { Id = AccountId.New(), EmailAddress = "bob@example.org" };
        await _db.Accounts.AddAsync(other, Ct);
        await _db.Mail.SaveContentAsync(new MessageContent(_messages["First"], "hello", false, [], []), Ct);
        var storage = new DeviceStorage(_db.Accounts, _db.Mail, NullLogger<DeviceStorage>.Instance);

        var listed = await storage.ListAsync(Ct);

        Assert.Equal(2, listed.Count);
        Assert.Equal(1, listed.Single(a => a.AccountId == _account.Id).Messages);
        Assert.Equal(0, listed.Single(a => a.EmailAddress == "bob@example.org").Bytes);
        Assert.Equal(1, await storage.FreeAsync(_account.Id, Ct));
        Assert.All(await storage.ListAsync(Ct), a => Assert.Equal(0, a.Messages));
    }
}

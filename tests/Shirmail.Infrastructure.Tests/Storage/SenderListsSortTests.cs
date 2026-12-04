// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Blocked and allowed senders, kept in SQLite, sort real mail between the inbox and Spam (server first).</summary>
public sealed class SenderListsSortTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;
    private OperationProcessor _processor = null!;
    private SynchronizeAccount _sync = null!;
    private SenderLists _senders = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server.AddFolder("Junk", SpecialFolder.Junk);
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        _processor = new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        _sync = new SynchronizeAccount(access, _db.Mail, _processor, NullLogger<SynchronizeAccount>.Instance);
        _senders = new SenderLists(new SqliteSenderListStore(_db.Database), _db.Mail, new MessageActions(_db.Mail, _db.Operations, _processor), TimeProvider.System, NullLogger<SenderLists>.Instance);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private async Task<IReadOnlyList<string>> SubjectsAsync(SpecialFolder role)
    {
        var folder = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == role);
        return [.. (await _db.Mail.GetMessagesAsync(folder.Id, 0, 100, false, Ct)).Select(m => m.Subject).Order()];
    }

    [Fact]
    public async Task Lists_are_kept_moved_and_removed()
    {
        Assert.Equal(SenderRuleProblem.Invalid, (await _senders.AddAsync("not an address", SenderListKind.Blocked, Ct)).Problem);
        var domain = (await _senders.AddAsync("promo.test", SenderListKind.Blocked, Ct)).Rule!;
        await _senders.LearnAsync(["Friend@Good.test", null, "friend@good.test"], SenderListKind.Allowed, Ct);
        Assert.Equal(["@promo.test", "friend@good.test"], (await _senders.ListAsync(Ct)).Select(r => r.Pattern).Order());

        // "Report spam" on the friend: the same address moves to the other list, never in both.
        await _senders.LearnAsync(["friend@good.test"], SenderListKind.Blocked, Ct);
        var friend = (await _senders.ListAsync(Ct)).Single(r => r.Pattern == "friend@good.test");
        Assert.Equal(SenderListKind.Blocked, friend.Kind);
        Assert.Equal(2, (await _senders.ListAsync(Ct)).Count);

        await _senders.MoveAsync(friend, SenderListKind.Allowed, Ct);
        await _senders.RemoveAsync(domain.Id, Ct);
        var left = Assert.Single(await _senders.ListAsync(Ct));
        Assert.Equal(SenderListKind.Allowed, left.Kind);
    }

    [Fact]
    public async Task Blocked_senders_go_to_spam_and_allowed_ones_come_back_to_the_inbox()
    {
        _server["INBOX"].Add("Deal", from: "offers@deals.promo.test");
        _server["INBOX"].Add("Hello", from: "friend@good.test");
        _server["Junk"].Add("Lunch?", from: "friend@good.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        var junk = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Junk);
        await _sync.ExecuteAsync(_account.Id, junk.Id, Ct);
        Assert.Equal(0, await _senders.SortAsync(_account.Id, Ct)); // no list yet: nothing moves

        await _senders.AddAsync("@promo.test", SenderListKind.Blocked, Ct);
        await _senders.AddAsync("friend@good.test", SenderListKind.Allowed, Ct);
        Assert.Equal(2, await _senders.SortAsync(_account.Id, Ct));
        await _processor.WhenIdleAsync(_account.Id);
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        await _sync.ExecuteAsync(_account.Id, junk.Id, Ct);

        Assert.Equal(["Hello", "Lunch?"], await SubjectsAsync(SpecialFolder.Inbox));
        Assert.Equal(["Deal"], await SubjectsAsync(SpecialFolder.Junk));
        Assert.Contains(_server.Commands, c => c.StartsWith("MOVE", StringComparison.Ordinal) || c.StartsWith("COPY", StringComparison.Ordinal));
        Assert.Equal(0, await _senders.SortAsync(_account.Id, Ct)); // sorted already
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>The kind of each message is kept, sorted later for messages cached before, and read back for the Stacks page.</summary>
public sealed class StackStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly MailboxAddress Me = new("Ada", "ada@example.org");

    private readonly TempDatabase _db = new();
    private Account _account = null!;
    private MailFolder _inbox = null!;
    private MailFolder _archive = null!;
    private uint _uid;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var folders = await _db.Mail.SaveFoldersAsync(
            _account.Id,
            [
                new RemoteFolder("INBOX", "INBOX", '/', SpecialFolder.Inbox, true),
                new RemoteFolder("Archive", "Archive", '/', SpecialFolder.Archive, true),
            ],
            Ct);
        _inbox = folders.Single(f => f.Role == SpecialFolder.Inbox);
        _archive = folders.Single(f => f.Role == SpecialFolder.Archive);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private RemoteMessage Message(string from, int hours, MailKind kind = MailKind.Unknown, string? listId = null, uint? uid = null) =>
        new(uid ?? ++_uid, "Subject " + hours, new MailboxAddress(null, from), [Me], Start.AddHours(hours), "preview", MessageMarks.Seen, false, 100, null)
        {
            Kind = kind,
            ListId = listId,
        };

    private Task StoreAsync(MailFolder folder, params RemoteMessage[] messages) =>
        _db.Mail.ApplySyncAsync(new FolderSyncBatch(folder.Id, new FolderStatus(1, _uid + 1, messages.Length, 0, 0), messages, null), Ct);

    [Fact]
    public async Task Stack_rows_carry_the_kind_the_list_and_the_account_newest_first()
    {
        await StoreAsync(_inbox,
            Message("anne@example.net", 1, MailKind.Person),
            Message("digest@weekly.example", 3, MailKind.Newsletter, "<digest.weekly.example>"));
        await StoreAsync(_archive, Message("bob@example.net", 2, MailKind.Person));

        var rows = await _db.Mail.GetStackRowsAsync([_inbox.Id, _archive.Id], 100, Ct);

        Assert.Equal(["digest@weekly.example", "bob@example.net", "anne@example.net"], rows.Select(r => r.Message.From!.Address));
        Assert.Equal(MailKind.Newsletter, rows[0].Kind);
        Assert.Equal("<digest.weekly.example>", rows[0].ListId);
        Assert.All(rows, r => Assert.Equal(_account.Id, r.AccountId));
        Assert.Single(await _db.Mail.GetStackRowsAsync([_inbox.Id, _archive.Id], 1, Ct));
        Assert.Equal(2, (await _db.Mail.GetStackRowsAsync([_inbox.Id], 100, Ct)).Count);
        Assert.Empty(await _db.Mail.GetStackRowsAsync([], 100, Ct));
    }

    [Fact]
    public async Task Messages_cached_without_their_kind_are_sorted_later_and_a_new_pass_without_headers_keeps_it()
    {
        await StoreAsync(_inbox, Message("anne@example.net", 1), Message("news@shop.example", 2), Message("bob@example.net", 3, MailKind.Person));

        var unsorted = await _db.Mail.GetUnclassifiedUidsAsync(_inbox.Id, 10, Ct);
        Assert.Equal([2u, 1u], unsorted);
        Assert.Equal([2u], await _db.Mail.GetUnclassifiedUidsAsync(_inbox.Id, 1, Ct));

        await _db.Mail.ApplyClassificationAsync(_inbox.Id,
            [Message("news@shop.example", 2, MailKind.Newsletter, "Shop news <news.shop.example>", uid: 2), Message("anne@example.net", 1, MailKind.Unknown, uid: 1)], Ct);

        Assert.Equal([1u], await _db.Mail.GetUnclassifiedUidsAsync(_inbox.Id, 10, Ct));
        var news = (await _db.Mail.GetStackRowsAsync([_inbox.Id], 100, Ct)).Single(r => r.Message.Uid == 2);
        Assert.Equal(MailKind.Newsletter, news.Kind);
        Assert.Equal("Shop news <news.shop.example>", news.ListId);

        // A later synchronization that did not read the headers does not forget the kind.
        await StoreAsync(_inbox, Message("news@shop.example", 2, uid: 2));
        Assert.Equal(MailKind.Newsletter, (await _db.Mail.GetStackRowsAsync([_inbox.Id], 100, Ct)).Single(r => r.Message.Uid == 2).Kind);
    }
}

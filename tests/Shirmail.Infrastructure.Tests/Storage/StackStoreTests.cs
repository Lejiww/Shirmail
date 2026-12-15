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

    private RemoteMessage Mail(string from, string? name, double days, string to = "ada@example.org", bool unread = false, bool answered = false,
        bool starred = false, bool attachments = false, long size = 100, MailKind kind = MailKind.Person, string? listId = null) =>
        new(++_uid, "Subject " + _uid, new MailboxAddress(name, from), [new MailboxAddress(null, to)], Now.AddDays(-days), "preview",
            (unread ? MessageMarks.None : MessageMarks.Seen) | (answered ? MessageMarks.Answered : MessageMarks.None) | (starred ? MessageMarks.Flagged : MessageMarks.None),
            attachments, size, null)
        {
            Kind = kind,
            ListId = listId,
        };

    private static readonly DateTimeOffset Now = Start.AddDays(40);

    private StackQuery Query(StackGrouping grouping, params MailFolder[] folders) =>
        new([.. (folders.Length == 0 ? [_inbox, _archive] : folders).Select(f => f.Id)], grouping, new Dictionary<AccountId, string> { [_account.Id] = "ada@example.org" }, Now);

    private async Task<IReadOnlyList<MessageStack>> StacksAsync(StackQuery query, StackOrder order = StackOrder.Latest) =>
        MessageStacks.Arrange(await _db.Mail.GetStacksAsync(query, Ct), order, new HashSet<string>(), query.AccountAddresses);

    [Fact]
    public async Task By_sender_each_stack_adds_up_its_messages_and_carries_the_newest()
    {
        await StoreAsync(_inbox,
            Mail("maya@example.org", "Maya Chen", 5, size: 300),
            Mail("emma@studio.example", "Emma Laurent", 1, unread: true),
            Mail("MAYA@example.org", "Maya Chen", 0.5, answered: true, size: 700),
            Mail("emma@studio.example", "", 9, kind: MailKind.Newsletter));
        await StoreAsync(_archive, Mail("emma@studio.example", null, 20, unread: true));

        var stacks = await StacksAsync(Query(StackGrouping.Sender));

        Assert.Equal(["maya@example.org", "emma@studio.example"], stacks.Select(s => s.Key));
        var maya = stacks[0];
        Assert.Equal((2, 0, 1000L, 1), (maya.Count, maya.Unread, maya.Size, maya.Answered));
        Assert.Equal("Maya Chen", maya.Name);
        Assert.Equal(Now.AddDays(-5), maya.First);
        Assert.Equal(Now.AddDays(-0.5), maya.Latest.Message.Date);
        Assert.Equal(_account.Id, maya.Latest.AccountId);
        Assert.False(maya.HasBulkMail);
        var emma = stacks[1];
        Assert.Equal((3, 2), (emma.Count, emma.Unread));
        Assert.Equal("Emma Laurent", emma.Name);
        Assert.True(emma.HasBulkMail);
        Assert.Equal(Now.AddDays(-20), emma.First);

        // Only the folders asked, and nothing without them.
        Assert.Equal(2, (await StacksAsync(Query(StackGrouping.Sender, _inbox)))[1].Count);
        Assert.Empty(await _db.Mail.GetStacksAsync(Query(StackGrouping.Sender) with { Folders = [] }, Ct));
    }

    [Fact]
    public async Task The_period_and_the_unread_filter_narrow_what_is_grouped()
    {
        await StoreAsync(_inbox,
            Mail("maya@example.org", "Maya", 2),
            Mail("maya@example.org", "Maya", 30, unread: true),
            Mail("old@example.org", "Old", 300),
            Mail("emma@studio.example", "Emma", 3, unread: true));

        var week = await StacksAsync(Query(StackGrouping.Sender) with { Since = Now.AddDays(-7) });
        Assert.Equal(["maya@example.org", "emma@studio.example"], week.Select(s => s.Key));
        Assert.Equal(1, week[0].Count);

        var unread = await StacksAsync(Query(StackGrouping.Sender) with { UnreadOnly = true });
        Assert.Equal(["emma@studio.example", "maya@example.org"], unread.Select(s => s.Key));
        Assert.Equal(Now.AddDays(-30), unread[1].Latest.Message.Date);

        var both = Assert.Single(await StacksAsync(Query(StackGrouping.Sender) with { Since = Now.AddDays(-7), UnreadOnly = true }));
        Assert.Equal("emma@studio.example", both.Key);
        Assert.Equal(3, (await StacksAsync(Query(StackGrouping.Sender))).Count);
    }

    [Fact]
    public async Task By_kind_by_list_by_account_by_organization_and_by_attachments()
    {
        await StoreAsync(_inbox,
            Mail("anne@example.org", "Anne", 1),
            Mail("digest@weekly.example", "Digest", 2, kind: MailKind.Newsletter, listId: "\"The Digest\" <digest.weekly.example>"),
            Mail("bob@mail.guild.example", "Bob", 3, kind: MailKind.MailingList, listId: "Design guild <design.lists.example>", attachments: true),
            Mail("eve@guild.example", "Eve", 4, kind: MailKind.MailingList, listId: "<design.lists.example>"),
            Mail("old@example.org", "Old", 5, kind: MailKind.Unknown));

        Assert.Equal([MailKind.Person, MailKind.Newsletter, MailKind.MailingList, MailKind.Unknown], (await StacksAsync(Query(StackGrouping.Kind))).Select(s => s.Kind));

        var lists = await StacksAsync(Query(StackGrouping.MailingList));
        Assert.Equal(["digest.weekly.example", "design.lists.example"], lists.Select(s => s.Key));
        Assert.Equal("The Digest", lists[0].Name);
        Assert.Equal("Design guild", lists[1].Name);
        Assert.Equal(2, lists[1].Count);

        var account = Assert.Single(await StacksAsync(Query(StackGrouping.Account)));
        Assert.Equal((_account.Id, "ada@example.org", 5), (account.AccountId!.Value, account.Address, account.Count));

        var organizations = await StacksAsync(Query(StackGrouping.Organization), StackOrder.Count);
        Assert.Equal(["example.org", "guild.example", "weekly.example"], organizations.Select(s => s.Key));
        Assert.Equal(2, organizations[1].Count);

        Assert.Equal("bob@mail.guild.example", Assert.Single(await StacksAsync(Query(StackGrouping.Attachments))).Key);

        var coverage = await _db.Mail.GetStackCoverageAsync([_inbox.Id, _archive.Id], Ct);
        Assert.Equal(new StackCoverage(5, 1), coverage);
        Assert.Equal(new StackCoverage(0, 0), await _db.Mail.GetStackCoverageAsync([], Ct));
    }

    [Fact]
    public async Task By_address_an_alias_has_its_own_stack_and_an_address_passed_on_is_told()
    {
        await StoreAsync(_inbox,
            Mail("friend@example.net", "Friend", 1),
            Mail("shop@megadeals.example", "Mega Deals", 39, to: "ada+shop@example.org"),
            Mail("list@guild.example", "Guild", 3, to: "design@lists.example"),
            Mail("promo0@spam0.example", "Promo 0", 20, to: "ADA+shop@example.org"),
            Mail("promo1@spam1.example", "Promo 1", 21, to: "ada+shop@example.org"),
            Mail("promo2@spam2.example", "Promo 2", 22, to: "ada+shop@example.org"),
            Mail("promo3@spam3.example", "Promo 3", 23, to: "ada+shop@example.org"),
            Mail("same.day@megadeals.example", "Mega Deals", 38.5, to: "ada+shop@example.org"));

        var stacks = await StacksAsync(Query(StackGrouping.Address));

        Assert.Equal(["ada@example.org", MessageStacks.OtherAddressKey, "ada+shop@example.org"], stacks.Select(s => s.Key));
        Assert.Null(stacks[1].Address);
        Assert.Null(stacks[0].Exposure);
        Assert.Null(stacks[1].Exposure);
        var exposure = stacks[2].Exposure;
        Assert.NotNull(exposure);
        Assert.Equal("shop@megadeals.example", exposure.FirstSender.Address);
        Assert.Equal("Mega Deals", exposure.FirstSender.DisplayName);
        Assert.Equal(4, exposure.LaterSenders);
    }

    [Fact]
    public async Task Weekly_counts_cover_the_last_twelve_weeks()
    {
        await StoreAsync(_inbox, Mail("a@example.org", "A", 0), Mail("a@example.org", "A", 1), Mail("a@example.org", "A", 8), Mail("a@example.org", "A", 39));
        await StoreAsync(_archive, Mail("a@example.org", "A", 200));

        var weeks = Assert.Single(await StacksAsync(Query(StackGrouping.Sender))).Weekly;

        Assert.Equal(12, weeks.Count);
        Assert.Equal(2, weeks[^1]);
        Assert.Equal(1, weeks[^2]);
        Assert.Equal(1, weeks[^6]);
        Assert.Equal(4, weeks.Sum());
    }

    [Fact]
    public async Task A_stack_opens_on_its_newest_messages_and_its_senders_and_gives_every_message_to_an_action()
    {
        await StoreAsync(_inbox,
            Mail("digest@weekly.example", "Digest", 1, kind: MailKind.Newsletter, unread: true),
            Mail("digest@weekly.example", "Digest", 3, kind: MailKind.Newsletter, starred: true),
            Mail("Shop@deals.example", "Shop", 2, kind: MailKind.Newsletter),
            Mail("anne@example.org", "Anne", 0));
        await StoreAsync(_archive, Mail("shop@deals.example", null, 9, kind: MailKind.Newsletter));
        var query = Query(StackGrouping.Kind);
        var key = ((int)MailKind.Newsletter).ToString(System.Globalization.CultureInfo.InvariantCulture);

        var details = await _db.Mail.GetStackDetailsAsync(query, key, 3, 1, Ct);

        Assert.Equal([1d, 2d, 3d], details.Messages.Select(m => (Now - m.Message.Date).TotalDays));
        Assert.All(details.Messages, m => Assert.Equal(MailKind.Newsletter, m.Kind));
        Assert.Equal(2, details.SenderCount);
        Assert.Equal([_account.Id], details.Accounts);
        var sender = Assert.Single(details.Senders);
        Assert.Equal(("digest@weekly.example", "Digest", 2, 1), (sender.Address, sender.Name, sender.Count, sender.Unread));
        Assert.Equal(Now.AddDays(-3), sender.First);
        var all = await _db.Mail.GetStackDetailsAsync(query, key, 50, 50, Ct);
        Assert.Equal(("shop@deals.example", "Shop", 2), (all.Senders[1].Address, all.Senders[1].Name, all.Senders[1].Count));

        var targets = await _db.Mail.GetStackTargetsAsync(query, key, Ct);
        Assert.Equal(4, targets.Count);
        Assert.Equal(details.Messages[0].Message.Key, targets[0].Key);
        Assert.All(targets, t => Assert.Equal(_account.Id, t.AccountId));
        Assert.Equal(1, targets.Count(t => t.FolderId == _archive.Id));
        Assert.Equal(1, targets.Count(t => t.Flags.HasFlag(MessageMarks.Flagged)));
        Assert.Equal(1, targets.Count(t => !t.Flags.HasFlag(MessageMarks.Seen)));
        Assert.Equal(["digest@weekly.example", "shop@deals.example"], targets.Select(t => t.Sender).Distinct().Order(StringComparer.Ordinal));
        Assert.Empty(await _db.Mail.GetStackTargetsAsync(query, "nothing", Ct));
        Assert.Empty((await _db.Mail.GetStackDetailsAsync(query with { Folders = [] }, key, 50, 50, Ct)).Messages);
    }

    [Fact]
    public async Task A_mailbox_far_larger_than_what_a_page_could_load_is_grouped_whole()
    {
        const int Total = 120_000;
        for (var done = 0; done < Total; done += 20_000)
        {
            await StoreAsync(_inbox, [.. Enumerable.Range(done, 20_000).Select(i => Mail($"sender{i % 400}@shop{i % 37}.example", "Sender", i / 5000d, unread: i % 10 == 0))]);
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var stacks = await StacksAsync(Query(StackGrouping.Sender), StackOrder.Count);
        watch.Stop();

        Assert.Equal(Total, stacks.Sum(s => s.Count));
        Assert.Equal(Total / 10, stacks.Sum(s => s.Unread));
        Assert.Equal(Total, (await _db.Mail.GetStackCoverageAsync([_inbox.Id], Ct)).Messages);
        Assert.Equal(stacks[0].Count, (await _db.Mail.GetStackTargetsAsync(Query(StackGrouping.Sender), stacks[0].Key, Ct)).Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"grouping {Total} messages took {watch.Elapsed}");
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
        var news = Assert.Single(await _db.Mail.GetStacksAsync(Query(StackGrouping.MailingList, _inbox), Ct)).Latest;
        Assert.Equal(2u, news.Message.Uid);
        Assert.Equal(MailKind.Newsletter, news.Kind);
        Assert.Equal("Shop news <news.shop.example>", news.ListId);

        // A later synchronization that did not read the headers does not forget the kind.
        await StoreAsync(_inbox, Message("news@shop.example", 2, uid: 2));
        Assert.Equal(MailKind.Newsletter, Assert.Single(await _db.Mail.GetStacksAsync(Query(StackGrouping.MailingList, _inbox), Ct)).Latest.Kind);
    }
}

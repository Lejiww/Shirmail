// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class MessageStacksTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly AccountId Home = new(Guid.Parse("0f0e0d0c-0b0a-0908-0706-050403020100"));
    private static readonly AccountId Work = new(Guid.Parse("1f1e1d1c-1b1a-1918-1716-151413121110"));
    private static readonly Dictionary<AccountId, string> Addresses = new() { [Home] = "alex@example.org", [Work] = "alex@work.example" };
    private static long _key;

    private static StackRow Row(string from, string name, int ageDays, MailKind kind = MailKind.Person, string to = "alex@example.org",
        bool unread = false, bool answered = false, bool attachments = false, long size = 1000, string? listId = null, AccountId? account = null)
    {
        var flags = (unread ? MessageMarks.None : MessageMarks.Seen) | (answered ? MessageMarks.Answered : MessageMarks.None);
        var message = new MessageSummary(new MessageKey(++_key), new FolderId(1), (uint)_key, 1, $"Subject {_key}", new MailboxAddress(name, from),
            [new MailboxAddress(null, to)], Now.AddDays(-ageDays), "Preview", flags, attachments, size);
        return new StackRow(message, account ?? Home, kind, listId);
    }

    private static IReadOnlyList<MessageStack> Build(IEnumerable<StackRow> rows, StackGrouping by, StackOrder order = StackOrder.Latest, params string[] pinned) =>
        MessageStacks.Build(rows, by, order, new HashSet<string>(pinned), Addresses);

    [Fact]
    public void By_sender_the_stack_with_the_newest_message_comes_first()
    {
        var rows = new[]
        {
            Row("maya@example.org", "Maya Chen", 5),
            Row("emma@studio.example", "Emma Laurent", 1, unread: true),
            Row("MAYA@example.org", "Maya Chen", 0, answered: true),
            Row("emma@studio.example", "", 9),
        };

        var stacks = Build(rows, StackGrouping.Sender);

        Assert.Equal(["maya@example.org", "emma@studio.example"], stacks.Select(s => s.Key));
        Assert.Equal(2, stacks[0].Count);
        Assert.Equal("Maya Chen", stacks[0].Name);
        Assert.Equal(1, stacks[0].Answered);
        Assert.Equal(1, stacks[1].Unread);
        Assert.Equal(Now.AddDays(-9), stacks[1].First);
        Assert.Equal("Emma Laurent", stacks[1].Name);
    }

    [Fact]
    public void Pinned_stacks_stay_on_top_and_the_order_can_change()
    {
        var rows = new[]
        {
            Row("a@one.example", "A", 0, size: 10),
            Row("b@two.example", "B", 3, unread: true, size: 9000),
            Row("b@two.example", "B", 4, unread: true),
            Row("c@three.example", "C", 9),
        };

        Assert.Equal("c@three.example", Build(rows, StackGrouping.Sender, StackOrder.Latest, "Sender:c@three.example")[0].Key);
        Assert.True(Build(rows, StackGrouping.Sender, StackOrder.Latest, "Sender:c@three.example")[0].IsPinned);
        Assert.Equal("b@two.example", Build(rows, StackGrouping.Sender, StackOrder.Unread)[0].Key);
        Assert.Equal("b@two.example", Build(rows, StackGrouping.Sender, StackOrder.Count)[0].Key);
        Assert.Equal("b@two.example", Build(rows, StackGrouping.Sender, StackOrder.Size)[0].Key);
    }

    [Theory]
    [InlineData("news@mail.example.org", "example.org")]
    [InlineData("anne@example.org", "example.org")]
    [InlineData("shop@deals.example.co.uk", "example.co.uk")]
    [InlineData("x@localhost", "localhost")]
    [InlineData("broken", null)]
    public void The_organization_is_the_domain_without_the_mail_servers_prefixes(string address, string? expected) =>
        Assert.Equal(expected, MessageStacks.OrganizationOf(address));

    [Fact]
    public void By_kind_by_list_by_account_and_by_attachments()
    {
        var rows = new[]
        {
            Row("anne@example.org", "Anne", 1),
            Row("digest@weekly.example", "Digest", 2, MailKind.Newsletter, listId: "\"The Digest\" <digest.weekly.example>"),
            Row("bob@guild.example", "Bob", 3, MailKind.MailingList, listId: "Design guild <design.lists.example>", attachments: true),
            Row("eve@guild.example", "Eve", 4, MailKind.MailingList, listId: "<design.lists.example>", account: Work),
            Row("old@example.org", "Old", 5, MailKind.Unknown),
        };

        var kinds = Build(rows, StackGrouping.Kind);
        Assert.Equal([MailKind.Person, MailKind.Newsletter, MailKind.MailingList, MailKind.Unknown], kinds.Select(s => s.Kind));

        var lists = Build(rows, StackGrouping.MailingList);
        Assert.Equal(["digest.weekly.example", "design.lists.example"], lists.Select(s => s.Key));
        Assert.Equal("Design guild", lists[1].Name);
        Assert.Equal(2, lists[1].Count);

        var accounts = Build(rows, StackGrouping.Account);
        Assert.Equal([Home, Work], accounts.Select(s => s.AccountId!.Value));
        Assert.Equal("alex@work.example", accounts[1].Address);

        Assert.Equal("bob@guild.example", Assert.Single(Build(rows, StackGrouping.Attachments)).Key);
    }

    [Fact]
    public void By_address_aliases_get_their_own_stack_and_a_passed_on_address_is_told()
    {
        var rows = new List<StackRow>
        {
            Row("friend@example.net", "Friend", 1),
            Row("shop@megadeals.example", "Mega Deals", 90, to: "alex+shop@example.org"),
            Row("list@guild.example", "Guild", 3, to: "design@lists.example"),
        };
        rows.AddRange(Enumerable.Range(0, 4).Select(i => Row($"promo{i}@spam{i}.example", $"Promo {i}", 20 + i, to: "alex+shop@example.org")));

        var stacks = Build(rows, StackGrouping.Address);

        Assert.Equal(["alex@example.org", MessageStacks.OtherAddressKey, "alex+shop@example.org"], stacks.Select(s => s.Key));
        Assert.Null(stacks[1].Address);
        var exposure = MessageStacks.Exposure(stacks[2]);
        Assert.NotNull(exposure);
        Assert.Equal("shop@megadeals.example", exposure.FirstSender.Address);
        Assert.Equal(4, exposure.LaterSenders);
        Assert.Null(MessageStacks.Exposure(stacks[0]));
    }

    [Fact]
    public void A_big_providers_domain_says_nothing_about_the_recipient()
    {
        var message = Row("a@example.net", "A", 1, to: "someone.else@gmail.com").Message;
        Assert.Null(MessageStacks.RecipientOf(message, "alex@gmail.com"));
        Assert.Equal("alex+news@gmail.com", MessageStacks.RecipientOf(Row("a@example.net", "A", 1, to: "alex+news@gmail.com").Message, "alex@gmail.com"));
        Assert.Equal("contact@example.org", MessageStacks.RecipientOf(Row("a@example.net", "A", 1, to: "contact@example.org").Message, "alex@example.org"));
    }

    [Fact]
    public void Weekly_counts_cover_the_last_twelve_weeks()
    {
        var stack = Build([Row("a@example.org", "A", 0), Row("a@example.org", "A", 1), Row("a@example.org", "A", 8), Row("a@example.org", "A", 200)], StackGrouping.Sender)[0];
        var weeks = stack.Weekly(Now);
        Assert.Equal(12, weeks.Count);
        Assert.Equal(2, weeks[^1]);
        Assert.Equal(1, weeks[^2]);
        Assert.Equal(3, weeks.Sum());
    }

    [Theory]
    [InlineData("anne@example.org", null, null, null, null, null, MailKind.Person)]
    [InlineData("news@shop.example", null, null, "<https://shop.example/u>", null, null, MailKind.Newsletter)]
    [InlineData("anne@example.org", "<design.lists.example>", "<mailto:design@lists.example>", "<mailto:leave@lists.example>", null, null, MailKind.MailingList)]
    [InlineData("anne@example.org", "<announce.lists.example>", "NO", null, null, null, MailKind.Newsletter)]
    [InlineData("robot@forge.example", null, null, null, "auto-generated", null, MailKind.Notification)]
    [InlineData("anne@example.org", null, null, null, "no", null, MailKind.Person)]
    [InlineData("billing@power.example", null, null, null, null, "bulk", MailKind.Notification)]
    [InlineData("no-reply@bank.example", null, null, null, null, null, MailKind.Notification)]
    [InlineData("notifications+abc@forge.example", null, null, null, null, null, MailKind.Notification)]
    [InlineData("noreen@example.org", null, null, null, null, null, MailKind.Person)]
    public void The_kind_of_mail_comes_from_its_headers(string from, string? listId, string? listPost, string? unsubscribe, string? autoSubmitted, string? precedence, MailKind expected) =>
        Assert.Equal(expected, MailKinds.Classify(from, new MailKindHeaders(listId, listPost, unsubscribe, autoSubmitted, precedence)));

    [Theory]
    [InlineData("\"Design guild\" <Design.Lists.Example>", "design.lists.example", "Design guild")]
    [InlineData("<digest.weekly.example>", "digest.weekly.example", null)]
    [InlineData("digest.weekly.example", "digest.weekly.example", null)]
    [InlineData("not a list id", null, null)]
    [InlineData("", null, null)]
    public void A_list_id_gives_the_list_and_its_name(string header, string? id, string? name)
    {
        var list = MailingList.Parse(header);
        Assert.Equal(id, list?.Id);
        Assert.Equal(name, list?.Name);
    }
}

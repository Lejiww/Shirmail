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

    private static string? Key(StackRow row, StackGrouping by) => MessageStacks.KeyOf(
        by, row.Message.From?.Address, row.Message.To.Select(t => t.Address), row.Kind, row.ListId, row.AccountId, row.Message.HasAttachments, Addresses);

    private static MessageStack Stack(StackRow latest, StackGrouping by, int count = 1, int unread = 0, long size = 0) =>
        new(Key(latest, by)!, by, latest) { Count = count, Unread = unread, Size = size, Name = latest.Message.From?.Name };

    [Fact]
    public void A_sender_is_one_stack_whatever_the_case_of_its_address()
    {
        Assert.Equal("maya@example.org", Key(Row(" MAYA@example.org", "Maya Chen", 0), StackGrouping.Sender));
        Assert.Equal(Key(Row("maya@example.org", "Maya", 5), StackGrouping.Sender), Key(Row("MAYA@example.org", "Maya Chen", 0), StackGrouping.Sender));
        Assert.Null(Key(Row(" ", "Nobody", 0), StackGrouping.Sender));
        Assert.Equal("studio.example", Key(Row("emma@mail.studio.example", "Emma", 0), StackGrouping.Organization));
    }

    [Fact]
    public void Pinned_stacks_stay_on_top_and_the_order_can_change()
    {
        var stacks = new[]
        {
            Stack(Row("a@one.example", "A", 0), StackGrouping.Sender, size: 10),
            Stack(Row("b@two.example", "B", 3, unread: true), StackGrouping.Sender, count: 2, unread: 2, size: 10_000),
            Stack(Row("c@three.example", "C", 9), StackGrouping.Sender),
        };
        IReadOnlyList<MessageStack> Arrange(StackOrder order, params string[] pinned) => MessageStacks.Arrange(stacks, order, new HashSet<string>(pinned), Addresses);

        Assert.Equal(["a@one.example", "b@two.example", "c@three.example"], Arrange(StackOrder.Latest).Select(s => s.Key));
        Assert.Equal("c@three.example", Arrange(StackOrder.Latest, "Sender:c@three.example")[0].Key);
        Assert.True(Arrange(StackOrder.Latest, "Sender:c@three.example")[0].IsPinned);
        Assert.False(Arrange(StackOrder.Latest)[0].IsPinned);
        Assert.Equal("b@two.example", Arrange(StackOrder.Unread)[0].Key);
        Assert.Equal("b@two.example", Arrange(StackOrder.Count)[0].Key);
        Assert.Equal("b@two.example", Arrange(StackOrder.Size)[0].Key);
        Assert.Equal("B", Arrange(StackOrder.Size)[0].Name);
        Assert.Equal("b@two.example", Arrange(StackOrder.Size)[0].Address);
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
        var person = Row("anne@example.org", "Anne", 1);
        var list = Row("bob@guild.example", "Bob", 3, MailKind.MailingList, listId: "Design guild <design.lists.example>", attachments: true);
        var work = Row("eve@guild.example", "Eve", 4, MailKind.MailingList, listId: "<design.lists.example>", account: Work);

        Assert.Equal("1", Key(person, StackGrouping.Kind));
        Assert.Equal(MailKind.MailingList, MessageStacks.Arrange([Stack(list, StackGrouping.Kind)], StackOrder.Latest, new HashSet<string>(), Addresses)[0].Kind);

        Assert.Null(Key(person, StackGrouping.MailingList));
        Assert.Equal("design.lists.example", Key(list, StackGrouping.MailingList));
        Assert.Equal(Key(list, StackGrouping.MailingList), Key(work, StackGrouping.MailingList));
        var named = MessageStacks.Arrange([Stack(list, StackGrouping.MailingList)], StackOrder.Latest, new HashSet<string>(), Addresses)[0];
        Assert.Equal("Design guild", named.Name);
        Assert.Equal("design.lists.example", named.Address);

        var account = MessageStacks.Arrange([Stack(work, StackGrouping.Account)], StackOrder.Latest, new HashSet<string>(), Addresses)[0];
        Assert.Equal(Work, account.AccountId);
        Assert.Equal("alex@work.example", account.Address);

        Assert.Null(Key(person, StackGrouping.Attachments));
        Assert.Equal("bob@guild.example", Key(list, StackGrouping.Attachments));
    }

    [Fact]
    public void By_address_aliases_get_their_own_stack_and_a_passed_on_address_is_told()
    {
        Assert.Equal("alex@example.org", Key(Row("friend@example.net", "Friend", 1), StackGrouping.Address));
        Assert.Equal("alex+shop@example.org", Key(Row("shop@megadeals.example", "Mega Deals", 90, to: "Alex+Shop@example.org"), StackGrouping.Address));
        Assert.Equal(MessageStacks.OtherAddressKey, Key(Row("list@guild.example", "Guild", 3, to: "design@lists.example"), StackGrouping.Address));
        var other = MessageStacks.Arrange([Stack(Row("list@guild.example", "Guild", 3, to: "design@lists.example"), StackGrouping.Address)], StackOrder.Latest, new HashSet<string>(), Addresses)[0];
        Assert.Null(other.Address);
        Assert.Null(other.Name);

        var first = new StackSender("shop@megadeals.example", "Mega Deals", 1, 0, Now.AddDays(-90), Now.AddDays(-90));
        var exposure = MessageStacks.ExposureOf("alex+shop@example.org", first, senders: 5, later: 4);
        Assert.NotNull(exposure);
        Assert.Equal("shop@megadeals.example", exposure.FirstSender.Address);
        Assert.Equal(4, exposure.LaterSenders);
        Assert.Null(MessageStacks.ExposureOf("alex+shop@example.org", first, senders: 5, later: 2));
        Assert.Null(MessageStacks.ExposureOf("alex+shop@example.org", first, senders: 3, later: 3));
        Assert.Null(MessageStacks.ExposureOf(MessageStacks.OtherAddressKey, first, senders: 9, later: 8));
    }

    [Fact]
    public void A_big_providers_domain_says_nothing_about_the_recipient()
    {
        var message = Row("a@example.net", "A", 1, to: "someone.else@gmail.com").Message;
        Assert.Null(MessageStacks.RecipientOf(message, "alex@gmail.com"));
        Assert.Equal("alex+news@gmail.com", MessageStacks.RecipientOf(Row("a@example.net", "A", 1, to: "alex+news@gmail.com").Message, "alex@gmail.com"));
        Assert.Equal("contact@example.org", MessageStacks.RecipientOf(Row("a@example.net", "A", 1, to: "contact@example.org").Message, "alex@example.org"));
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

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class SubscriptionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

    private static FolderDigest Digest(long folder, uint uid, string address, int daysAgo, string? list = null, bool oneClick = false) =>
        new(new FolderId(folder), new MessageDigest(uid, new MailboxAddress(null, address), Now.AddDays(-daysAgo), 1000, MessageMarks.None, $"Subject {uid}")
        {
            ListUnsubscribe = list,
            OneClickUnsubscribe = oneClick,
        });

    [Fact]
    public void Only_senders_with_an_unsubscribe_link_are_kept_with_all_their_messages_newest_first()
    {
        var subscriptions = MailboxCleanup.GroupSubscriptions(
        [
            Digest(1, 1, "news@letter.test", 30),
            Digest(2, 2, "News@Letter.test", 2, "<https://letter.test/new>", oneClick: true),
            Digest(1, 3, "news@letter.test", 10, "<https://letter.test/old>"),
            Digest(1, 4, "friend@home.test", 1),
            Digest(1, 5, "deals@shop.test", 5, "<mailto:leave@shop.test>"),
        ]);

        Assert.Equal(["news@letter.test", "deals@shop.test"], subscriptions.Select(s => s.Sender.Address));
        var letter = subscriptions[0];
        Assert.Equal([2u, 3u, 1u], letter.Messages.Select(m => m.Digest.Uid));
        Assert.Equal(3, letter.Sender.Count);
        // The newest link wins: an old one may be dead.
        Assert.Equal(UnsubscribeWay.OneClick, letter.Options.Best);
        Assert.Equal("https://letter.test/new", letter.Options.OneClick!.ToString());
        Assert.Equal(UnsubscribeWay.Mail, subscriptions[1].Options.Best);
    }

    [Fact]
    public void No_list_no_subscription()
    {
        Assert.Empty(MailboxCleanup.GroupSubscriptions([Digest(1, 1, "friend@home.test", 1)]));
    }
}

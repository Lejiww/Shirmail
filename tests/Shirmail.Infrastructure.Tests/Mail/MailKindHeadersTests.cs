// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MimeKit;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>The kind of a message is read from the list and automatic-sending headers fetched with its envelope.</summary>
public sealed class MailKindHeadersTests
{
    private static HeaderList Headers(params (string Name, string Value)[] fields)
    {
        var headers = new HeaderList();
        foreach (var (name, value) in fields)
        {
            headers.Add(name, value);
        }

        return headers;
    }

    [Fact]
    public void Headers_not_fetched_leave_the_message_unsorted()
    {
        Assert.Equal(MailKind.Unknown, MailKitImapSession.KindOf(null, "anne@example.net"));
        Assert.Null(MailKitImapSession.ListIdOf(null));
    }

    [Fact]
    public void Each_kind_is_recognized_from_real_headers()
    {
        Assert.Equal(MailKind.Person, MailKitImapSession.KindOf(Headers(), "anne@example.net"));
        Assert.Equal(MailKind.Newsletter, MailKitImapSession.KindOf(Headers(("List-Unsubscribe", "<https://shop.example/u?id=1>")), "news@shop.example"));
        Assert.Equal(MailKind.MailingList, MailKitImapSession.KindOf(
            Headers(("List-Id", "Design guild <design.lists.example>"), ("List-Post", "<mailto:design@lists.example>")), "bob@example.net"));
        Assert.Equal(MailKind.Notification, MailKitImapSession.KindOf(Headers(("Auto-Submitted", "auto-generated")), "robot@forge.example"));
        Assert.Equal(MailKind.Notification, MailKitImapSession.KindOf(Headers(("Precedence", "bulk")), "billing@power.example"));
        Assert.Equal(MailKind.Notification, MailKitImapSession.KindOf(Headers(), "no-reply@bank.example"));
    }

    [Fact]
    public void The_list_id_is_kept_only_when_it_names_a_list()
    {
        Assert.Equal("Design guild <design.lists.example>", MailKitImapSession.ListIdOf(Headers(("List-Id", " Design guild <design.lists.example> "))));
        Assert.Null(MailKitImapSession.ListIdOf(Headers(("List-Id", "not a list"))));
        Assert.Null(MailKitImapSession.ListIdOf(Headers()));
    }
}

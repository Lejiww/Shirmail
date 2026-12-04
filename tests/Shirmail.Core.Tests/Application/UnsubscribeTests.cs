// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class UnsubscribeTests
{
    [Fact]
    public void One_click_is_used_only_when_the_list_declares_it()
    {
        var header = "<https://news.test/u/42>, <mailto:leave@news.test?subject=Unsubscribe%20me>";
        var oneClick = UnsubscribeOptions.Parse(header, oneClick: true);
        Assert.Equal(UnsubscribeWay.OneClick, oneClick.Best);
        Assert.Equal("https://news.test/u/42", oneClick.OneClick!.ToString());
        Assert.Equal("leave@news.test", oneClick.MailTo);
        Assert.Equal("Unsubscribe me", oneClick.MailSubject);

        var web = UnsubscribeOptions.Parse("<https://news.test/u/42>", oneClick: false);
        Assert.Equal(UnsubscribeWay.Web, web.Best);
        Assert.Null(web.OneClick);
    }

    [Theory]
    [InlineData("<http://news.test/u>")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("<mailto:not an address>")]
    [InlineData("")]
    [InlineData(null)]
    public void Unsafe_or_unreadable_links_are_left_out(string? header) =>
        Assert.Equal(UnsubscribeWay.None, UnsubscribeOptions.Parse(header, oneClick: true).Best);

    [Fact]
    public void Mail_is_the_way_when_there_is_no_link() =>
        Assert.Equal(UnsubscribeWay.Mail, UnsubscribeOptions.Parse("<mailto:leave@news.test>", oneClick: false).Best);
}

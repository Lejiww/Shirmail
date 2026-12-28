// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;

namespace Shirmail.Core.Tests.Application;

/// <summary>What a phone says of itself decides how much of the network the mail uses; a computer says nothing.</summary>
public sealed class MailPaceTests
{
    [Fact]
    public void A_device_that_says_nothing_listens_and_checks_at_the_interval_of_the_settings()
    {
        var pace = new MailPace();

        Assert.True(pace.Listens);
        Assert.False(pace.IsSparing);
        Assert.Equal(TimeSpan.FromMinutes(1), pace.CheckInterval(TimeSpan.FromMinutes(1)));
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, false)]
    public void Only_a_screen_off_on_mobile_data_stops_listening(bool inSight, bool screenOn, bool mobileData, bool listens)
    {
        var pace = new MailPace { IsInSight = inSight, IsScreenOn = screenOn, IsOnMobileData = mobileData };

        Assert.Equal(listens, pace.Listens);
        Assert.Equal(!inSight, pace.IsSparing);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Without_a_network_nothing_out_of_sight_listens_nor_checks(bool inSight, bool screenOn, bool active)
    {
        var pace = new MailPace { IsInSight = inSight, IsScreenOn = screenOn, HasNetwork = false };

        Assert.Equal(active, pace.Listens);
        Assert.Equal(active, pace.CanCheck);
        Assert.Equal(active ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(15), pace.CheckInterval(TimeSpan.FromMinutes(5)));

        pace.HasNetwork = true;
        Assert.True(pace.Listens);
        Assert.True(pace.CanCheck);
    }

    [Fact]
    public void With_the_screen_off_on_mobile_data_a_check_is_worth_making_although_nothing_listens()
    {
        var pace = new MailPace { IsInSight = false, IsScreenOn = false, IsOnMobileData = true };

        Assert.False(pace.Listens);
        Assert.True(pace.CanCheck);
    }

    [Fact]
    public void Who_prefers_instant_mail_is_listened_for_with_the_screen_off_on_mobile_data_too()
    {
        var pace = new MailPace { IsInSight = false, IsScreenOn = false, IsOnMobileData = true };
        var told = 0;
        pace.Changed += (_, _) => told++;

        pace.ListensOnMobileData = true;
        Assert.True(pace.Listens);
        Assert.True(pace.IsSparing);
        Assert.Equal(TimeSpan.FromMinutes(5), pace.CheckInterval(TimeSpan.FromMinutes(5)));

        // Without a network, there is still nothing to listen to.
        pace.HasNetwork = false;
        Assert.False(pace.Listens);

        pace.HasNetwork = true;
        pace.ListensOnMobileData = false;
        Assert.False(pace.Listens);
        Assert.Equal(4, told);
    }

    [Fact]
    public void While_nothing_listens_the_checks_are_at_least_a_quarter_of_an_hour_apart()
    {
        var pace = new MailPace { IsInSight = false, IsScreenOn = false, IsOnMobileData = true };

        Assert.Equal(TimeSpan.FromMinutes(15), pace.CheckInterval(TimeSpan.FromMinutes(1)));
        Assert.Equal(TimeSpan.FromMinutes(15), pace.CheckInterval(TimeSpan.FromMinutes(5)));
        Assert.Equal(TimeSpan.FromMinutes(30), pace.CheckInterval(TimeSpan.FromMinutes(30)));
    }

    [Fact]
    public async Task Who_waits_to_listen_again_is_told_as_soon_as_it_may()
    {
        var pace = new MailPace { IsInSight = false, IsScreenOn = false, IsOnMobileData = true };
        var waiting = pace.WhenListeningAsync(TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);

        pace.IsOnMobileData = false;
        await waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(pace.WhenListeningAsync(TestContext.Current.CancellationToken).IsCompleted);
    }

    [Fact]
    public void A_change_is_told_only_when_it_changes_something()
    {
        var pace = new MailPace();
        var told = 0;
        pace.Changed += (_, _) => told++;

        // In sight, neither the network nor the screen matters.
        pace.IsOnMobileData = true;
        pace.IsOnMobileData = true;
        Assert.Equal(0, told);

        pace.IsInSight = false;
        Assert.Equal(1, told);
        pace.IsScreenOn = false;
        Assert.Equal(2, told);
        pace.IsScreenOn = false;
        Assert.Equal(2, told);
    }
}

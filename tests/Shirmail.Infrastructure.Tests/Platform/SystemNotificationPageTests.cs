// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Infrastructure.Platform.Notifications;

namespace Shirmail.Infrastructure.Tests.Platform;

/// <summary>The page of the system about notifications: which tool opens it on each Linux desktop, and none where it is not known.</summary>
public sealed class SystemNotificationPageTests
{
    [Theory]
    [InlineData("GNOME", "gnome-control-center", "notifications")]
    [InlineData("ubuntu:GNOME", "gnome-control-center", "notifications")]
    [InlineData("KDE", "systemsettings", "kcm_notifications")]
    [InlineData("X-Cinnamon", "cinnamon-settings", "notifications")]
    [InlineData("XFCE", "xfce4-notifyd-config", null)]
    public void Each_desktop_opens_its_own_tool(string desktop, string program, string? argument)
    {
        var page = SystemNotificationPage.ForLinux(desktop, _ => true);
        Assert.Equal(program, page?.Program);
        Assert.Equal(argument is null ? [] : [argument], page!.Arguments);
    }

    [Fact]
    public void Plasma_5_has_its_tool_under_another_name() =>
        Assert.Equal("systemsettings5", SystemNotificationPage.ForLinux("KDE", tool => tool == "systemsettings5")?.Program);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sway")]
    public void A_desktop_without_a_known_tool_has_no_page(string? desktop) =>
        Assert.Null(SystemNotificationPage.ForLinux(desktop, _ => true));

    [Fact]
    public void A_tool_that_is_not_installed_is_not_offered() =>
        Assert.Null(SystemNotificationPage.ForLinux("GNOME", _ => false));

    [Fact]
    public void A_tool_that_cannot_start_says_so() =>
        Assert.False(new SystemNotificationPage("shirmail-no-such-tool", []).TryOpen());
}

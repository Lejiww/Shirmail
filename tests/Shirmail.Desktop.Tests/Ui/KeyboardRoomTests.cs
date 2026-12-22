// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The room a phone page keeps for the keyboard, with a screen of 780 and a keyboard of 300.</summary>
public sealed class KeyboardRoomTests
{
    [Fact]
    public void A_page_running_under_the_keyboard_ends_at_its_top_edge() =>
        Assert.Equal(324, PhoneShellView.CoveredBottom(780, new Rect(0, 456, 360, 300), runsUnderKeyboard: true));

    [Fact]
    public void A_window_already_shrunk_above_the_keyboard_keeps_all_its_page() =>
        Assert.Equal(0, PhoneShellView.CoveredBottom(480, new Rect(0, 180, 360, 300), runsUnderKeyboard: false));

    [Fact]
    public void A_keyboard_that_covers_nothing_takes_no_room()
    {
        Assert.Equal(0, PhoneShellView.CoveredBottom(780, new Rect(0, 780, 360, 0), runsUnderKeyboard: true));
        Assert.Equal(0, PhoneShellView.CoveredBottom(480, new Rect(0, 500, 360, 300), runsUnderKeyboard: true));
    }
}

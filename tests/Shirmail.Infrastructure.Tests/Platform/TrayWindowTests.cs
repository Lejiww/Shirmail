// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.InteropServices;
using Shirmail.Infrastructure.Platform.Notifications;

namespace Shirmail.Infrastructure.Tests.Platform;

/// <summary>
/// The notification-area icon's window on Windows: it must hear the <c>TaskbarCreated</c> broadcast of a
/// restarted Explorer, which a message-only window never receives. No icon is shown by default.
/// </summary>
public sealed class TrayWindowTests
{
    private const uint ParentAncestor = 1; // GA_PARENT

    [Fact]
    public void The_icon_window_is_a_hidden_top_level_window_that_hears_a_restarted_taskbar()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows notification area only.");
            return;
        }

        using var tray = new WindowsTrayNotifier();
        tray.EnsureWindow();
        Assert.NotEqual(IntPtr.Zero, tray.Window);

        // Top-level (its parent is the desktop), so broadcasts reach it; never visible.
        Assert.Equal(GetDesktopWindow(), GetAncestor(tray.Window, ParentAncestor));
        Assert.False(IsWindowVisible(tray.Window));

        SendMessage(tray.Window, RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
        Assert.Equal(1, tray.TaskbarRecreations);

        // No icon was shown: none is added by the message.
        Assert.False(tray.IconAdded);
    }

    [Fact]
    public void A_shown_icon_is_added_back_when_the_taskbar_is_created_again()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("SHIRMAIL_NOTIFY_SMOKE") != "1")
        {
            Assert.Skip("Set SHIRMAIL_NOTIFY_SMOKE=1 on Windows to show a real notification-area icon.");
            return;
        }

        using var tray = new WindowsTrayNotifier();
        tray.ShowIcon("Shirmail (test)");
        Assert.True(tray.IconAdded);

        SendMessage(tray.Window, RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);

        Assert.Equal(1, tray.TaskbarRecreations);
        Assert.True(tray.IconAdded);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}

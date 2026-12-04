// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Closing the window keeps Shirmail running behind its notification-area icon; "Quit" ends it.</summary>
public sealed class TrayUiTests
{
    [AvaloniaFact]
    public void Closing_the_window_hides_it_and_says_once_that_Shirmail_keeps_running()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        shell.TrayAvailable = true;
        var window = harness.ShowMainWindow(shell);
        var closed = false;
        window.Closed += (_, _) => closed = true;

        window.Close();
        UiHarness.Pump();

        Assert.False(closed);
        Assert.False(window.IsVisible);
        Assert.True(harness.Session.Current.TrayHintShown);
        var hint = Assert.Single(harness.Notifier.Shown);
        Assert.Equal(harness.Localizer["tray.hint"], hint.Body);

        // The notification, the icon or its menu bring the window back.
        harness.Notifier.LastClicked!.Invoke();
        UiHarness.Pump();
        Assert.True(window.IsVisible);

        window.Close();
        UiHarness.Pump();
        Assert.False(window.IsVisible);
        Assert.Single(harness.Notifier.Shown); // the notice is shown once only
        shell.ShowWindowCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(window.IsVisible);

        shell.QuitCommand.Execute(null);
        window.Close();
        UiHarness.Pump();
        Assert.True(shell.IsQuitting);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void Without_the_icon_or_with_the_setting_off_closing_closes()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        shell.TrayAvailable = true;
        harness.Session.Current = harness.Session.Current with { CloseToTray = false };
        var window = harness.ShowMainWindow(shell);
        var closed = false;
        window.Closed += (_, _) => closed = true;

        Assert.False(shell.KeepsRunningWhenClosed);
        window.Close();
        UiHarness.Pump();

        Assert.True(closed);
        Assert.Empty(harness.Notifier.Shown);
    }

    [AvaloniaFact]
    public void The_menu_offers_open_compose_check_and_quit_and_closes_after_a_choice()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var menu = new TrayMenuWindow { DataContext = shell };
        menu.ShowAt(new PixelPoint(800, 600));
        UiHarness.Pump();

        Assert.Equal(harness.Localizer["tray.menu"], Avalonia.Automation.AutomationProperties.GetName(menu));
        Assert.Same(shell.ShowWindowCommand, UiHarness.Find<Button>(menu, "OpenItem").Command);
        Assert.Same(shell.NewMessageCommand, UiHarness.Find<Button>(menu, "NewMessageItem").Command);
        Assert.Same(shell.SyncNowCommand, UiHarness.Find<Button>(menu, "CheckMailItem").Command);
        var quit = UiHarness.Find<Button>(menu, "QuitItem");
        Assert.Same(shell.QuitCommand, quit.Command);

        UiHarness.Capture(menu, "tray-menu");
        var closed = false;
        menu.Closed += (_, _) => closed = true;
        quit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiHarness.Pump();
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void The_menu_opens_at_the_pointer_with_its_own_size_not_the_default_window_size()
    {
        using var harness = new UiHarness();
        var menu = new TrayMenuWindow { DataContext = harness.CreateShell() };
        var anchor = new PixelPoint(1900, 1050);
        menu.ShowAt(anchor);
        UiHarness.Pump();

        var screen = menu.Screens.Primary!;
        var size = PixelSize.FromSize(menu.ClientSize, screen.Scaling);
        Assert.True(size.Width < 600 && size.Height < 600, $"menu size {size}");
        Assert.Equal(TrayMenuWindow.Place(anchor, size, screen.WorkingArea), menu.Position);
        // Its bottom-right corner is at the pointer (the icon), not hundreds of pixels away.
        Assert.Equal(anchor, new PixelPoint(menu.Position.X + size.Width, menu.Position.Y + size.Height));
        menu.Close();
    }

    [Theory]
    [InlineData(1900, 1050, 1690, 850)] // bottom-right taskbar: above and left of the pointer
    [InlineData(100, 1050, 0, 850)] // near the left edge: kept on screen
    [InlineData(1900, 10, 1690, 0)] // taskbar on top: kept below the top of the working area
    public void The_menu_opens_next_to_the_pointer_inside_the_working_area(int x, int y, int expectedX, int expectedY)
    {
        var position = TrayMenuWindow.Place(new PixelPoint(x, y), new PixelSize(210, 200), new PixelRect(0, 0, 1920, 1050));
        Assert.Equal(new PixelPoint(expectedX, expectedY), position);
    }
}

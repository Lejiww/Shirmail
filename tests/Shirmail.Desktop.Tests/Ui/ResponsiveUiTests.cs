// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;

namespace Shirmail.Desktop.Tests.Ui;

public sealed class ResponsiveUiTests
{
    [AvaloniaFact]
    public void Narrow_window_alternates_list_and_reading_with_a_back_button()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 860, height: 760);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.OnWidthChanged(860);
        UiHarness.Pump();

        Assert.True(shell.IsNarrow);
        Assert.True(shell.IsNavigationCollapsed);
        Assert.True(UiHarness.Find<Border>(window, "MessageListPane").IsVisible);
        Assert.False(UiHarness.Find<Border>(window, "ReadingPane").IsVisible);
        UiHarness.Capture(window, "narrow-list");

        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        Assert.False(UiHarness.Find<Border>(window, "MessageListPane").IsVisible);
        Assert.True(UiHarness.Find<Border>(window, "ReadingPane").IsVisible);
        Assert.True(UiHarness.Find<Button>(window, "BackButton").IsVisible);
        UiHarness.Capture(window, "narrow-reading");

        mailbox.CloseReadingCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Border>(window, "MessageListPane").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Navigation_reopens_when_the_window_is_wide_again_unless_the_user_chose()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        shell.OnWidthChanged(1100);
        Assert.True(shell.IsNavigationCollapsed);
        shell.OnWidthChanged(1500);
        Assert.False(shell.IsNavigationCollapsed);

        shell.ToggleNavigationCommand.Execute(null); // user collapses it explicitly
        shell.OnWidthChanged(1600);
        Assert.True(shell.IsNavigationCollapsed);
    }
}

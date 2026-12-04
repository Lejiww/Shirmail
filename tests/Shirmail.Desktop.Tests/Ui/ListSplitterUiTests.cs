// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The edge between the list and the reading pane can be moved, and the list stays readable at any width.</summary>
public sealed class ListSplitterUiTests
{
    private static ColumnDefinition ListColumn(Window window) => UiHarness.Find<Grid>(window, "ContentGrid").ColumnDefinitions[0];

    [AvaloniaFact]
    public void The_width_chosen_for_the_list_is_kept_and_applied()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 800);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.OnWidthChanged(1500);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<GridSplitter>(window, "ListSplitter").IsVisible);

        shell.OnMessageListResized(520);
        Assert.Equal(520, harness.Session.Current.MessageListWidth);
        window.Width = 1490; // the next layout applies it
        UiHarness.Pump();
        Assert.Equal(520, ListColumn(window).ActualWidth, 1);

        shell.OnMessageListResized(50); // never narrower than the minimum
        Assert.Equal(UserPreferences.MinMessageListWidth, harness.Session.Current.MessageListWidth);
        window.Close();
    }

    [AvaloniaFact]
    public void A_wide_list_leaves_room_for_the_reading_pane_when_the_window_shrinks()
    {
        using var harness = new UiHarness();
        harness.Session.Current = harness.Session.Current with { MessageListWidth = 1100 };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1200, height: 800);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.OnWidthChanged(1200);
        UiHarness.Pump();

        var grid = UiHarness.Find<Grid>(window, "ContentGrid");
        Assert.True(grid.ColumnDefinitions[1].ActualWidth >= 360 - 1, $"reading pane {grid.ColumnDefinitions[1].ActualWidth}");
        window.Close();
    }

    [AvaloniaFact]
    public void A_very_narrow_window_shows_the_whole_list_without_minimum_widths()
    {
        using var harness = new UiHarness();
        harness.Session.Current = harness.Session.Current with { MessageListWidth = 900 };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 560, height: 760);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        window.Width = 550;
        UiHarness.Pump();

        Assert.True(shell.IsNarrow);
        var grid = UiHarness.Find<Grid>(window, "ContentGrid");
        var pane = UiHarness.Find<Border>(window, "MessageListPane");
        Assert.False(UiHarness.Find<GridSplitter>(window, "ListSplitter").IsVisible);
        Assert.True(pane.Bounds.Width <= grid.Bounds.Width + 0.5, $"list {pane.Bounds.Width}, room {grid.Bounds.Width}");
        window.Close();
    }

    [AvaloniaFact]
    public void In_a_narrow_list_the_sender_never_runs_under_the_time()
    {
        using var harness = new UiHarness();
        harness.Session.Current = harness.Session.Current with { MessageListWidth = UserPreferences.MinMessageListWidth };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 800);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.OnWidthChanged(1500);
        UiHarness.Pump();
        UiHarness.Capture(window, "narrow-list-column");

        var rows = UiHarness.Find<ListBox>(window, "MessageList").GetVisualDescendants().OfType<ListBoxItem>().ToList();
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            var sender = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("sender"));
            var time = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("time"));
            var senderRight = sender.TranslatePoint(new Point(sender.Bounds.Width, 0), row)!.Value.X;
            var timeLeft = time.TranslatePoint(new Point(0, 0), row)!.Value.X;
            Assert.True(senderRight <= timeLeft, $"sender ends at {senderRight}, time starts at {timeLeft}");
        }

        window.Close();
    }
}

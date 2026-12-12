// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Menus float above the window: rounded panel, layered shadow, no scroll arrows.</summary>
public sealed class ContextMenuUiTests
{
    [AvaloniaFact]
    public void The_message_menu_and_its_move_submenu_are_rounded_floating_panels_without_scroll_arrows()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        var row = (ListBoxItem)UiHarness.Find<ListBox>(window, "MessageList").ContainerFromIndex(0)!;
        var owner = row.GetVisualDescendants().OfType<Grid>().First(g => g.ContextMenu is not null);
        var menu = owner.ContextMenu!;
        menu.Open(owner);
        UiHarness.Pump();

        AssertFloatingPanel(menu.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "MenuPanel"), "context menu");
        Assert.False(menu.WindowManagerAddShadowHint); // our rounded shadow, not the rectangle of the system
        Assert.DoesNotContain(menu.GetVisualDescendants().OfType<RepeatButton>(), b => b.IsEffectivelyVisible);
        UiHarness.Settle(200);
#pragma warning disable CS0618 // PNG is the default encoder; the options overload adds nothing here.
        TopLevel.GetTopLevel(menu)?.CaptureRenderedFrame()?.Save(Path.Combine(UiHarness.ScreenshotDirectory, "context-menu.png"));
#pragma warning restore CS0618

        var move = menu.GetLogicalDescendants().OfType<MenuItem>().Single(i => i.ItemsSource is not null);
        move.IsSubMenuOpen = true;
        UiHarness.Pump();
        var popup = move.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
        Assert.True(popup.IsOpen);
        var panel = (Border)popup.Child!;
        AssertFloatingPanel(panel, "move submenu");
        Assert.Equal(UiHarness.ResourceColor("Brush.Menu.Background"), ((Avalonia.Media.ISolidColorBrush)panel.Background!).Color);
        // Even when the folders do not fit (a short screen), no arrow buttons: the wheel scrolls.
        panel.MaxHeight = 120;
        UiHarness.Pump();
        var scroller = panel.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height, "the submenu should overflow for this check");
        Assert.DoesNotContain(panel.GetVisualDescendants().OfType<RepeatButton>(), b => b.IsEffectivelyVisible);
        Assert.Equal(ScrollBarVisibility.Hidden, panel.GetVisualDescendants().OfType<ScrollViewer>().First().VerticalScrollBarVisibility);

        menu.Close();

        // Dark theme: the panel sits a step above the card, its edge drawn.
        var app = Avalonia.Application.Current!;
        var previous = app.RequestedThemeVariant;
        try
        {
            app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            menu.Open(owner);
            UiHarness.Settle(200);
#pragma warning disable CS0618 // PNG is the default encoder; the options overload adds nothing here.
            TopLevel.GetTopLevel(menu)?.CaptureRenderedFrame()?.Save(Path.Combine(UiHarness.ScreenshotDirectory, "context-menu-dark.png"));
#pragma warning restore CS0618
            var dark = menu.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "MenuPanel");
            Assert.NotEqual(UiHarness.ResourceColor("Brush.Surface.Card"), ((Avalonia.Media.ISolidColorBrush)dark.Background!).Color);
            menu.Close();
        }
        finally
        {
            app.RequestedThemeVariant = previous;
        }

        window.Close();
    }

    [AvaloniaFact]
    public void The_longest_label_of_the_message_menu_is_shown_whole_in_french()
    {
        using var harness = new UiHarness(language: "fr");
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        var row = (ListBoxItem)UiHarness.Find<ListBox>(window, "MessageList").ContainerFromIndex(0)!;
        var owner = row.GetVisualDescendants().OfType<Grid>().First(g => g.ContextMenu is not null);
        var menu = owner.ContextMenu!;
        menu.Open(owner);
        UiHarness.Settle(200);

        var panel = menu.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "MenuPanel");
        var right = panel.TranslatePoint(new Point(panel.Bounds.Width, 0), panel)!.Value.X;
        foreach (var item in menu.GetLogicalDescendants().OfType<MenuItem>().Where(i => i.IsEffectivelyVisible && i.Parent == menu))
        {
            var label = item.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == item.Header as string);
            var end = label.TranslatePoint(new Point(label.DesiredSize.Width, 0), panel)!.Value.X;
            Assert.True(end <= right, $"« {item.Header} » runs out of the menu");
            Assert.True(label.Bounds.Width >= label.TextLayout.Width - 0.5, $"« {item.Header} » is cut ({label.Bounds.Width:0} of {label.TextLayout.Width:0})");
            // The label sits in a column shared by every row: none of its parents may be narrower than it.
            foreach (var parent in label.GetVisualAncestors().OfType<Control>().TakeWhile(c => c != item))
            {
                Assert.True(parent.Bounds.Width >= label.DesiredSize.Width - 0.5, $"« {item.Header} » is cut ({parent.Bounds.Width:0} of {label.DesiredSize.Width:0})");
            }
        }

#pragma warning disable CS0618 // PNG is the default encoder; the options overload adds nothing here.
        TopLevel.GetTopLevel(menu)?.CaptureRenderedFrame()?.Save(Path.Combine(UiHarness.ScreenshotDirectory, "context-menu-fr.png"));
#pragma warning restore CS0618
        menu.Close();
        window.Close();
    }

    private static void AssertFloatingPanel(Border panel, string what)
    {
        Assert.True(panel.CornerRadius.TopLeft >= 10, $"{what}: corners not rounded ({panel.CornerRadius})");
        Assert.True(panel.BoxShadow.Count >= 2, $"{what}: no layered shadow");
        Assert.True(panel.Margin.Bottom > 0 && panel.Margin.Left > 0, $"{what}: no room for the shadow");
    }
}

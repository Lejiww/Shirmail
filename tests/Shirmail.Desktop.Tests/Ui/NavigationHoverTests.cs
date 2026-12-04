// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Rows and folders rest on their hover colour made transparent (hover itself is instant, NoHoverFlashTests),
/// never on transparent white, which flashed light on the dark navigation.
/// </summary>
public sealed class NavigationHoverTests
{
    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void The_idle_background_of_a_folder_is_the_hover_colour_made_transparent(string theme)
    {
        var variant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        Color Get(string key) => Avalonia.Application.Current!.TryGetResource(key, variant, out var value) && value is ISolidColorBrush brush ? brush.Color : throw new InvalidOperationException(key);

        foreach (var (idleKey, hoverKey) in new[] { ("Brush.Nav.Idle", "Brush.Nav.Hover"), ("Brush.Row.Idle", "Brush.Row.Hover") })
        {
            var idle = Get(idleKey);
            var hover = Get(hoverKey);
            Assert.Equal(0, idle.A);
            Assert.Equal((hover.R, hover.G, hover.B), (idle.R, idle.G, idle.B));
        }

        // Design rule: in the menu, hover is a shade of the New message colour (a turquoise tint), in both themes.
        var navHover = Get("Brush.Nav.Hover");
        Assert.True(navHover.G > navHover.R && navHover.B > navHover.R, $"menu hover {navHover} is not tinted with the accent");
    }

    [AvaloniaFact]
    public void Mail_rows_rest_on_their_transparent_hover_colour_and_hover_with_a_shade_of_the_menu()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        var row = (ListBoxItem)UiHarness.Find<ListBox>(window, "MessageList").ContainerFromIndex(3)!;
        var presenter = row.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        Assert.Equal(UiHarness.ResourceColor("Brush.Row.Idle"), ((ISolidColorBrush)presenter.Background!).Color);

        // Light theme: a grey drawn from the navigation colour (neutral, no blue or warm cast).
        var hover = UiHarness.ResourceColor("Brush.Row.Hover");
        var nav = UiHarness.ResourceColor("Brush.Surface.Sidebar");
        Assert.True(Math.Abs((hover.R - hover.B) - (nav.R - nav.B)) <= 2, $"row hover {hover} is not a shade of the menu {nav}");
        window.Close();
    }

    [AvaloniaFact]
    public void Folders_use_it_when_they_are_not_hovered()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        var folder = (ListBoxItem)UiHarness.Find<ListBox>(window, "UserFolderList").ContainerFromIndex(0)!;
        var presenter = folder.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        Assert.Equal(UiHarness.ResourceColor("Brush.Nav.Idle"), ((ISolidColorBrush)presenter.Background!).Color);
        window.Close();
    }
}

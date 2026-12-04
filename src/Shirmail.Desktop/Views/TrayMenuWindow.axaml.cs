// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Shirmail.Desktop.Views;

/// <summary>
/// Menu of the notification-area icon on Windows, drawn with the application theme. It opens next to
/// the pointer, inside the screen's working area, and closes when it loses focus, on Escape or after a choice.
/// </summary>
public sealed partial class TrayMenuWindow : Window
{
    private PixelPoint _anchor;

    public TrayMenuWindow()
    {
        InitializeComponent();
        AddHandler(Button.ClickEvent, OnItemClick, RoutingStrategies.Bubble, handledEventsToo: true);
        Deactivated += (_, _) => Close();
    }

    /// <summary>Opens the menu with its corner at <paramref name="anchor"/> (screen pixels), as system menus do.</summary>
    public void ShowAt(PixelPoint anchor)
    {
        _anchor = anchor;
        Opacity = 0;
        Show();
    }

    /// <summary>Position of the menu for a given size: above and left of the pointer, kept inside the working area.</summary>
    public static PixelPoint Place(PixelPoint anchor, PixelSize size, PixelRect workingArea)
    {
        var x = anchor.X - size.Width;
        var y = anchor.Y - size.Height;
        x = Math.Clamp(x, workingArea.X, Math.Max(workingArea.X, workingArea.Right - size.Width));
        y = Math.Clamp(y, workingArea.Y, Math.Max(workingArea.Y, workingArea.Bottom - size.Height));
        return new PixelPoint(x, y);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Reposition();
        Opacity = 1;
        Activate();
        this.FindControl<Button>("OpenItem")?.Focus(NavigationMethod.Unspecified);
    }

    /// <summary>The menu fits its content after it opens: it is placed again on its real size.</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && IsVisible)
        {
            Reposition();
        }
    }

    // The menu's own size (ClientSize), not Bounds: when the window opens, Bounds is still the default
    // window size (1024 x 768), which put the menu that far from the pointer, in the middle of the screen.
    private void Reposition()
    {
        var screen = Screens.ScreenFromPoint(_anchor) ?? Screens.Primary;
        if (screen is null || ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }

        Position = Place(_anchor, PixelSize.FromSize(ClientSize, screen.Scaling), screen.WorkingArea);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        base.OnKeyDown(e);
    }

    private void OnItemClick(object? sender, RoutedEventArgs e) => Close();
}

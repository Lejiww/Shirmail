// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>The command bar: the field keeps the focus, the arrows move in the list, Enter runs the line.</summary>
public sealed partial class CommandBarView : UserControl
{
    public CommandBarView()
    {
        InitializeComponent();
        CommandQuery.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
        CommandList.AddHandler(PointerReleasedEvent, OnListPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        CommandList.SelectionChanged += (_, _) =>
        {
            if (CommandList.SelectedItem is { } item)
            {
                CommandList.ScrollIntoView(item);
            }
        };
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        CommandQuery.Focus();
    }

    private void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not CommandBarViewModel bar)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                bar.Move(1);
                break;
            case Key.Up:
                bar.Move(-1);
                break;
            case Key.PageDown:
                bar.Move(8);
                break;
            case Key.PageUp:
                bar.Move(-8);
                break;
            case Key.Enter:
                bar.RunCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>A click on a line runs it.</summary>
    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Control { DataContext: CommandBarItem item } && DataContext is CommandBarViewModel bar)
        {
            bar.RunCommand.Execute(item);
        }
    }
}

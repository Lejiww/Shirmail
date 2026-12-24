// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Shirmail.Desktop.ViewModels;
using Shirmail.Mobile.Controls;

namespace Shirmail.Mobile.Views;

/// <summary>
/// The dialogs of the desktop shown on a phone: each card becomes a full-screen page. Its size, its rounded
/// edge, its shadow and its accent ring frame a dialog over a window; on a phone they would only cut its content.
/// </summary>
internal static class PhonePages
{
    private static bool _installed;

    public static void Install()
    {
        if (_installed)
        {
            return;
        }

        _installed = true;
        Control.LoadedEvent.AddClassHandler<Border>(OnBorderLoaded, RoutingStrategies.Direct);
        Control.LoadedEvent.AddClassHandler<ScrollViewer>(OnScrollerLoaded, RoutingStrategies.Direct);
        Control.LoadedEvent.AddClassHandler<Grid>(OnRowLoaded, RoutingStrategies.Direct);
        // A finger sliding on selectable text scrolls the page; it does not select (the desktop's mouse does).
        InputElement.PointerPressedEvent.AddClassHandler<SelectableTextBlock>(
            (_, e) => e.Handled |= e.Pointer.Type == PointerType.Touch, RoutingStrategies.Tunnel);
        InputElement.PointerPressedEvent.AddClassHandler<TextBox>(OnFieldPressed, RoutingStrategies.Tunnel);
        InputElement.PointerMovedEvent.AddClassHandler<TextBox>(OnFieldMoved, RoutingStrategies.Tunnel);
        InputElement.PointerReleasedEvent.AddClassHandler<TextBox>(OnFieldReleased, RoutingStrategies.Tunnel);
        // A slide that ends elsewhere (the page took the pointer) is not a tap on the field.
        InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((_, _) => RestoreField(), RoutingStrategies.Bubble, handledEventsToo: true);
        InputElement.PointerCaptureLostEvent.AddClassHandler<TextBox>((_, _) => RestoreField(), RoutingStrategies.Direct | RoutingStrategies.Bubble);
    }

    /// <summary>A server, its port and its security: the name of the server on a line of its own, full width.</summary>
    private static void StackServerRow(Grid row)
    {
        var children = row.Children.OrderBy(Grid.GetColumn).ToList();
        if (children.Count != 3)
        {
            return;
        }

        row.ColumnDefinitions = new ColumnDefinitions("96,10,*");
        row.RowDefinitions = new RowDefinitions("Auto,10,Auto");
        Grid.SetColumnSpan(children[0], 3);
        Grid.SetRow(children[1], 2);
        Grid.SetColumn(children[1], 0);
        Grid.SetRow(children[2], 2);
        Grid.SetColumn(children[2], 2);
    }

    /// <summary>
    /// A settings row (its label, its control on the right) is too narrow on a phone for a list, a field or a
    /// set of buttons: the control goes under its label, full width. A switch stays on the right, as on any phone.
    /// </summary>
    private static void OnRowLoaded(Grid row, RoutedEventArgs e)
    {
        if (row.Classes.Contains("serverRow") && row.RowDefinitions.Count == 0)
        {
            StackServerRow(row);
            return;
        }

        if (!row.Classes.Contains("row") || row.RowDefinitions.Count > 1 || row.ColumnDefinitions.Count < 2
            || row.ColumnDefinitions[0].Width.IsAuto)
        {
            return;
        }

        var controls = row.Children.Where(c => Grid.GetColumn(c) > 0).ToList();
        if (controls.Count == 0 || controls.All(c => c is ToggleSwitch or CheckBox))
        {
            return;
        }

        var columns = row.ColumnDefinitions.Count;
        row.RowDefinitions = new RowDefinitions("Auto,Auto");
        foreach (var label in row.Children.Where(c => Grid.GetColumn(c) == 0))
        {
            Grid.SetColumnSpan(label, columns);
        }

        if (controls.Count == 1)
        {
            var control = controls[0];
            Grid.SetColumn(control, 0);
            Grid.SetColumnSpan(control, columns);
            control.HorizontalAlignment = control is ComboBox or TextBox or ListBox or Grid or DockPanel ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        }

        foreach (var control in controls)
        {
            Grid.SetRow(control, 1);
            control.Margin = new Thickness(control.Margin.Left, 10, control.Margin.Right, control.Margin.Bottom);
        }
    }

    private static Point? _fieldTouch;
    private static TextBox? _touchedField;

    private static void RestoreField()
    {
        _touchedField = null;
        _fieldTouch = null;
    }

    /// <summary>
    /// A finger on a field that is not being typed in yet: the field does not take the press (it would hold the
    /// finger and start a selection), so the page can scroll. A short tap then starts typing and the keyboard
    /// opens; a slide only scrolls the page, as in any phone app.
    /// </summary>
    private static void OnFieldPressed(TextBox field, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch || field.IsFocused)
        {
            return;
        }

        _fieldTouch = e.GetPosition(null);
        _touchedField = field;
        // The scrolling of the page still sees the press: gestures read handled events too.
        e.Handled = true;
    }

    private static void OnFieldMoved(TextBox field, PointerEventArgs e)
    {
        if (_fieldTouch is { } start && e.Pointer.Type == PointerType.Touch)
        {
            var now = e.GetPosition(null);
            if (Math.Abs(now.X - start.X) > 10 || Math.Abs(now.Y - start.Y) > 10)
            {
                _fieldTouch = null;
            }
        }
    }

    private static void OnFieldReleased(TextBox field, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch || !ReferenceEquals(field, _touchedField))
        {
            return;
        }

        var tapped = _fieldTouch is not null;
        RestoreField();
        if (tapped && field.IsEnabled)
        {
            field.Focus(NavigationMethod.Pointer);
            field.CaretIndex = field.Text?.Length ?? 0;
        }
    }

    private static void OnScrollerLoaded(ScrollViewer scroller, RoutedEventArgs e)
    {
        // A touch focuses what it lands on; scrolling the page to it then would move the target from under the
        // finger and cancel the tap. The page scrolls with the finger, and to the field typed in (keyboard).
        scroller.BringIntoViewOnFocusChange = false;
        SmoothGlide.Attach(scroller);

        if (IsCardOrInCard(scroller))
        {
            scroller.MaxHeight = double.PositiveInfinity;
        }
    }

    private static bool IsCardOrInCard(Visual visual)
    {
        for (var parent = visual.GetVisualParent(); parent is not null; parent = parent.GetVisualParent())
        {
            if (parent is Border border && border.Classes.Contains("dialogCard"))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A short question (confirm, choose a folder, when to send, which occurrences) stays a dialog, as on any
    /// phone: centred, as wide as the screen allows. Everything else is a page.
    /// </summary>
    public static bool IsAlert(object? model) => model is IOverlayQuestion or FolderDialogViewModel;

    private static void OnBorderLoaded(Border card, RoutedEventArgs e)
    {
        if (!card.Classes.Contains("dialogCard"))
        {
            return;
        }

        if (IsAlert(card.DataContext))
        {
            card.Width = double.NaN;
            card.MaxWidth = 440;
            card.MinWidth = 0;
            card.HorizontalAlignment = HorizontalAlignment.Stretch;
            card.VerticalAlignment = VerticalAlignment.Center;
            card.Margin = new Thickness(16);
            card.Bind(Border.CornerRadiusProperty, card.GetResourceObservable("Radius.Card"));
            return;
        }

        card.Width = double.NaN;
        card.Height = double.NaN;
        card.MaxWidth = double.PositiveInfinity;
        card.MaxHeight = double.PositiveInfinity;
        card.MinWidth = 0;
        card.HorizontalAlignment = HorizontalAlignment.Stretch;
        card.VerticalAlignment = VerticalAlignment.Stretch;
        card.Margin = default;
        card.CornerRadius = default;
        card.BorderThickness = default;
        card.BoxShadow = default;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>
/// The "Accounts" page. View glue only: a row held by its handle follows the pointer (finger or mouse); the rows
/// it passes make room for it, and once let go the account takes that place in the order.
/// </summary>
public sealed partial class AccountsView : UserControl
{
    private ListBoxItem? _dragged;
    private int _from;
    private int _to;
    private double _startY;
    private double _step;

    public AccountsView()
    {
        InitializeComponent();
        AccountsPageList.AddHandler(PointerPressedEvent, OnHandlePressed, RoutingStrategies.Tunnel);
        AccountsPageList.AddHandler(PointerMovedEvent, OnHandleMoved, RoutingStrategies.Tunnel);
        AccountsPageList.AddHandler(PointerReleasedEvent, OnHandleReleased, RoutingStrategies.Tunnel);
        AccountsPageList.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(commit: false), RoutingStrategies.Tunnel);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        AccountsPageList.Focus();
    }

    private bool _narrow;

    /// <summary>
    /// Narrow (a phone): "Add an account" takes a line of its own, as wide as the page, above the two arrows;
    /// beside them it would run out of the screen with a long text or large letters. Each account keeps its gear
    /// without the word beside it, so that its name and address are not cut short.
    /// </summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var narrow = e.NewSize.Width < WelcomeView.PagedWidth;
        if (narrow == _narrow)
        {
            return;
        }

        _narrow = narrow;
        AccountsCard.Classes.Set("narrow", narrow);
        AccountsPageHeader.Margin = narrow ? new Thickness(16, 4, 16, 8) : new Thickness(28, 22, 18, 8);
        AccountsPageFooter.RowDefinitions = narrow ? new RowDefinitions("Auto,10,Auto") : new RowDefinitions("Auto");
        Grid.SetColumn(AccountsPageAdd, narrow ? 0 : 2);
        Grid.SetColumnSpan(AccountsPageAdd, narrow ? 3 : 1);
        Grid.SetRow((Control)AccountsPageFooter.Children[0], narrow ? 2 : 0);
        if (narrow)
        {
            AccountsPageAdd.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        }
        else
        {
            AccountsPageAdd.ClearValue(HorizontalContentAlignmentProperty);
        }
    }

    private void OnHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<Border>(includeSelf: true) is not { Name: "DragHandle" }
            || source.FindAncestorOfType<ListBoxItem>() is not { } row)
        {
            return;
        }

        _dragged = row;
        _from = _to = AccountsPageList.IndexFromContainer(row);
        _startY = e.GetPosition(AccountsPageList).Y;
        _step = row.Bounds.Height + row.Margin.Top + row.Margin.Bottom;
        row.Classes.Add("dragged");
        AccountsPageList.SelectedItem = row.DataContext;
        e.Pointer.Capture(AccountsPageList);
        e.Handled = true;
    }

    private void OnHandleMoved(object? sender, PointerEventArgs e)
    {
        if (_dragged is null || _step <= 0)
        {
            return;
        }

        var count = AccountsPageList.ItemCount;
        var offset = e.GetPosition(AccountsPageList).Y - _startY;
        offset = Math.Clamp(offset, -_from * _step, (count - 1 - _from) * _step);
        _dragged.RenderTransform = new TranslateTransform(0, offset);
        _to = Math.Clamp(_from + (int)Math.Round(offset / _step), 0, count - 1);

        // The rows between the old place and the new one move by one row to make room.
        for (var index = 0; index < count; index++)
        {
            if (index == _from || AccountsPageList.ContainerFromIndex(index) is not Control other)
            {
                continue;
            }

            var shift = index > _from && index <= _to ? -_step : index < _from && index >= _to ? _step : 0;
            other.RenderTransform = shift == 0 ? null : new TranslateTransform(0, shift);
        }

        e.Handled = true;
    }

    private void OnHandleReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragged is null)
        {
            return;
        }

        e.Handled = true;
        e.Pointer.Capture(null);
        EndDrag(commit: true);
    }

    private void EndDrag(bool commit)
    {
        if (_dragged is not { } row)
        {
            return;
        }

        _dragged = null;
        row.Classes.Remove("dragged");
        for (var index = 0; index < AccountsPageList.ItemCount; index++)
        {
            if (AccountsPageList.ContainerFromIndex(index) is Control control)
            {
                control.RenderTransform = null;
            }
        }

        if (commit && _to != _from && row.DataContext is AccountSettingsItemViewModel item && DataContext is AccountsSettingsViewModel accounts)
        {
            UiTasks.Observe(accounts.MoveToAsync(item, _to));
        }
    }
}

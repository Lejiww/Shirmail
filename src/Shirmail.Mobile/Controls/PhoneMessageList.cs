// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Shirmail.Mobile.Controls;

/// <summary>
/// The message list of a phone: rows drawn as one piece (<see cref="PhoneMessageRow"/>), prepared a little before the
/// finger brings them in, and older messages asked for well before the end of the list is reached.
/// </summary>
public sealed class PhoneMessageList : ListBox
{
    /// <summary>Rows are ready this far beyond the screen, as a part of its height.</summary>
    private const double PreparedAhead = 0.25;

    /// <summary>Older messages are asked for when fewer than this many screens are left below.</summary>
    private const double ScreensLeft = 4;

    public static readonly StyledProperty<bool> IsPickingProperty =
        AvaloniaProperty.Register<PhoneMessageList, bool>(nameof(IsPicking));

    public static readonly StyledProperty<ICommand?> PickCommandProperty =
        AvaloniaProperty.Register<PhoneMessageList, ICommand?>(nameof(PickCommand));

    public static readonly StyledProperty<ICommand?> StarCommandProperty =
        AvaloniaProperty.Register<PhoneMessageList, ICommand?>(nameof(StarCommand));

    public static readonly StyledProperty<ICommand?> LoadMoreCommandProperty =
        AvaloniaProperty.Register<PhoneMessageList, ICommand?>(nameof(LoadMoreCommand));

    public static readonly StyledProperty<ContextMenu?> RowMenuProperty =
        AvaloniaProperty.Register<PhoneMessageList, ContextMenu?>(nameof(RowMenu));

    private MessageRowLook? _look;
    private int _askedAt = -1;

    public PhoneMessageList()
    {
        AddHandler(ScrollViewer.ScrollChangedEvent, OnScrolled);
        // Other rows (a folder read again, new mail, the next page): the end may be asked for again.
        ItemsView.CollectionChanged += (_, _) => _askedAt = -1;
        ResourcesChanged += (_, _) => RenewLook();
        ActualThemeVariantChanged += (_, _) => RenewLook();
    }

    /// <summary>Rows are being ticked: every row shows its circle.</summary>
    public bool IsPicking
    {
        get => GetValue(IsPickingProperty);
        set => SetValue(IsPickingProperty, value);
    }

    /// <summary>Ticks or unticks the row whose avatar was pressed.</summary>
    public ICommand? PickCommand
    {
        get => GetValue(PickCommandProperty);
        set => SetValue(PickCommandProperty, value);
    }

    public ICommand? StarCommand
    {
        get => GetValue(StarCommandProperty);
        set => SetValue(StarCommandProperty, value);
    }

    /// <summary>Adds the older messages at the end of the list.</summary>
    public ICommand? LoadMoreCommand
    {
        get => GetValue(LoadMoreCommandProperty);
        set => SetValue(LoadMoreCommandProperty, value);
    }

    /// <summary>The menu of a row, opened by holding it.</summary>
    public ContextMenu? RowMenu
    {
        get => GetValue(RowMenuProperty);
        set => SetValue(RowMenuProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    internal MessageRowLook Look => _look ??= new MessageRowLook(this, FontFamily);

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new PhoneMessageRow(this) { ContextMenu = RowMenu };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsPickingProperty)
        {
            foreach (var row in Rows())
            {
                row.InvalidateVisual();
            }
        }
        else if (change.Property == RowMenuProperty)
        {
            foreach (var row in Rows())
            {
                row.ContextMenu = RowMenu;
            }
        }
        else if (change.Property == FontFamilyProperty)
        {
            RenewLook();
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (ItemsPanelRoot is VirtualizingStackPanel panel)
        {
            panel.CacheLength = PreparedAhead;
        }
    }

    private void OnScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer viewer || viewer.Viewport.Height <= 0 || ItemCount == 0)
        {
            return;
        }

        var left = viewer.Extent.Height - viewer.Offset.Y - viewer.Viewport.Height;
        if (left > viewer.Viewport.Height * ScreensLeft)
        {
            // Back up in the list: its end may be asked for again (a server that did not answer).
            _askedAt = -1;
            return;
        }

        // Once for the same rows: at the very end of a folder, nothing is asked again at each move of the finger.
        if (_askedAt != ItemCount && LoadMoreCommand is { } command && command.CanExecute(null))
        {
            _askedAt = ItemCount;
            command.Execute(null);
        }
    }

    private void RenewLook()
    {
        if (_look is null)
        {
            return;
        }

        _look = null;
        foreach (var row in Rows())
        {
            row.Refresh();
        }
    }

    private IEnumerable<PhoneMessageRow> Rows() => ItemsPanelRoot?.Children.OfType<PhoneMessageRow>() ?? [];
}

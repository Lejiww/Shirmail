// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// A day of the time grid: each child is placed from its start to its end minute, and side by side with the
/// events it overlaps (its column among <see cref="ColumnsProperty"/> columns). Height: 24 hours of
/// <see cref="HourHeight"/>.
/// </summary>
public sealed class DayColumnPanel : Panel
{
    /// <summary>Height of an hour when the token <c>Size.Calendar.Hour</c> cannot be read (the same value, checked by a test).</summary>
    public const double DefaultHourHeight = 52;

    public static readonly StyledProperty<double> HourHeightProperty =
        AvaloniaProperty.Register<DayColumnPanel, double>(nameof(HourHeight), DefaultHourHeight);

    public static readonly AttachedProperty<int> StartMinuteProperty =
        AvaloniaProperty.RegisterAttached<DayColumnPanel, Control, int>("StartMinute");

    public static readonly AttachedProperty<int> EndMinuteProperty =
        AvaloniaProperty.RegisterAttached<DayColumnPanel, Control, int>("EndMinute", 60);

    public static readonly AttachedProperty<int> ColumnProperty =
        AvaloniaProperty.RegisterAttached<DayColumnPanel, Control, int>("Column");

    public static readonly AttachedProperty<int> ColumnsProperty =
        AvaloniaProperty.RegisterAttached<DayColumnPanel, Control, int>("Columns", 1);

    /// <summary>Smallest height of a block, so that its title stays readable.</summary>
    public const double MinBlockHeight = 20;

    /// <summary>Room kept on the right of a day, to click the free time next to the events.</summary>
    public const double RightGap = 10;

    /// <summary>The room kept on the right, smaller on a phone where a week's columns are narrow.</summary>
    public static readonly StyledProperty<double> FreeRoomProperty =
        AvaloniaProperty.Register<DayColumnPanel, double>(nameof(FreeRoom), RightGap);

    public double FreeRoom
    {
        get => GetValue(FreeRoomProperty);
        set => SetValue(FreeRoomProperty, value);
    }

    static DayColumnPanel()
    {
        AffectsMeasure<DayColumnPanel>(HourHeightProperty, FreeRoomProperty);
        AffectsParentArrange<DayColumnPanel>(StartMinuteProperty, EndMinuteProperty, ColumnProperty, ColumnsProperty);
    }

    public double HourHeight
    {
        get => GetValue(HourHeightProperty);
        set => SetValue(HourHeightProperty, value);
    }

    public static int GetStartMinute(Control control) => control.GetValue(StartMinuteProperty);

    public static void SetStartMinute(Control control, int value) => control.SetValue(StartMinuteProperty, value);

    public static int GetEndMinute(Control control) => control.GetValue(EndMinuteProperty);

    public static void SetEndMinute(Control control, int value) => control.SetValue(EndMinuteProperty, value);

    public static int GetColumn(Control control) => control.GetValue(ColumnProperty);

    public static void SetColumn(Control control, int value) => control.SetValue(ColumnProperty, value);

    public static int GetColumns(Control control) => control.GetValue(ColumnsProperty);

    public static void SetColumns(Control control, int value) => control.SetValue(ColumnsProperty, value);

    /// <summary>Vertical position of a minute of the day.</summary>
    public double TopOf(double minutes) => minutes * HourHeight / 60;

    /// <summary>Minute of the day at a vertical position.</summary>
    public double MinuteAt(double y) => y * 60 / HourHeight;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 200 : availableSize.Width;
        foreach (var child in Children)
        {
            var (_, _, w, h) = Place(child, width);
            child.Measure(new Size(w, h));
        }

        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, HourHeight * 24);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children)
        {
            var (left, top, width, height) = Place(child, finalSize.Width);
            child.Arrange(new Rect(left, top, width, height));
        }

        return finalSize;
    }

    private (double Left, double Top, double Width, double Height) Place(Control child, double width)
    {
        // An item container (ContentPresenter) carries the values set by the item style.
        var start = Math.Clamp(GetStartMinute(child), 0, 24 * 60);
        var end = Math.Clamp(GetEndMinute(child), start, 24 * 60);
        var columns = Math.Max(1, GetColumns(child));
        var column = Math.Clamp(GetColumn(child), 0, columns - 1);
        var usable = Math.Max(0, width - FreeRoom);
        var columnWidth = usable / columns;
        var top = TopOf(start);
        var height = Math.Max(MinBlockHeight, TopOf(end) - top);
        // The last column of a group takes the free room: blocks overlap a little, as in common calendars.
        var blockWidth = column == columns - 1 ? columnWidth : columnWidth * 1.35;
        return (column * columnWidth, top, Math.Max(0, Math.Min(blockWidth, usable - column * columnWidth)), height);
    }
}

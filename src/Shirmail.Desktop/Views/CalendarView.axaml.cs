// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>
/// View glue of the calendar: the mouse (drag a block to move it, its bottom edge to change its length,
/// free time to create an event, double-click to open) and the keyboard. Every change goes through the
/// view model; during a drag a ghost shows where the event will be.
/// </summary>
public sealed partial class CalendarView : UserControl
{
    /// <summary>A drag starts after this distance, so that a click stays a click.</summary>
    private const double DragThreshold = 4;

    /// <summary>First hour shown when the time grid opens.</summary>
    private const int FirstVisibleHour = 7;

    private Drag? _drag;
    private bool _scrolled;

    public CalendarView()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
        TimeScroller.LayoutUpdated += (_, _) => ScrollToMorning();
    }

    private CalendarViewModel? Calendar => DataContext as CalendarViewModel;

    private bool _narrow;

    /// <summary>
    /// Narrow (a phone): the title has a line of its own above the buttons, and the calendar shows a day or a
    /// month; a week of seven columns is unreadable at that width.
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
        CalendarToolbar.RowDefinitions = narrow ? new RowDefinitions("Auto,Auto") : new RowDefinitions();
        Grid.SetColumn(CalendarTitle, narrow ? 0 : 2);
        Grid.SetColumnSpan(CalendarTitle, narrow ? 5 : 1);
        CalendarTitle.Margin = narrow ? new Thickness(0, 0, 0, 10) : default;
        foreach (var control in new Control[] { CalendarTodayButton, CalendarNavigation, CalendarModes })
        {
            Grid.SetRow(control, narrow ? 1 : 0);
        }

        if (narrow)
        {
            CalendarToolbar.Margin = new Thickness(12, 10, 12, 8);
        }
        else
        {
            CalendarToolbar.Margin = new Thickness(20, 14, 16, 12);
        }

        CalendarWorkWeekButton.IsVisible = !narrow;
        CalendarWeekButton.IsVisible = !narrow;
        ShowNarrowMode();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        ShowNarrowMode();
    }

    private void ShowNarrowMode()
    {
        if (_narrow && Calendar is { IsWorkWeek: true } or { IsWeek: true })
        {
            UiTasks.Observe(Calendar!.ShowModeCommand.ExecuteAsync(CalendarPeriod.Day));
        }
    }

    private sealed record Drag(CalendarDragKind Kind, Point Origin, CalendarEventBlockViewModel? Block, Control? Element, CalendarDayViewModel Day, int Minute)
    {
        public bool Started { get; set; }

        /// <summary>A finger: a short tap opens or creates, a slide scrolls; nothing is dragged.</summary>
        public bool IsTouch { get; init; }

        public CalendarDayViewModel TargetDay { get; set; } = Day;

        public int TargetMinute { get; set; } = Minute;
    }

    private void ScrollToMorning()
    {
        if (_scrolled || !TimeScroller.IsVisible || TimeScroller.Extent.Height <= 0)
        {
            return;
        }

        _scrolled = true;
        TimeScroller.Offset = new Vector(0, Math.Max(0, HourHeight * FirstVisibleHour - 8));
    }

    private double HourHeight => this.TryFindResource("Size.Calendar.Hour", ActualThemeVariant, out var value) && value is double height ? height : DayColumnPanel.DefaultHourHeight;

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Calendar is { } menuCalendar && e.GetCurrentPoint(this).Properties.IsRightButtonPressed && e.Source is Visual clicked
            && FindEvent(clicked) is { DataContext: CalendarEventBlockViewModel menuBlock } menuTarget)
        {
            menuCalendar.SelectCommand.Execute(menuBlock);
            ShowEventMenu(menuCalendar, menuBlock, menuTarget, atPointer: true);
            e.Handled = true;
            return;
        }

        if (Calendar is not { } calendar || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Visual source)
        {
            return;
        }

        if (source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return; // Buttons (toolbar, "+N more") handle their own clicks.
        }

        var eventElement = FindEvent(source);
        var block = eventElement?.DataContext as CalendarEventBlockViewModel;
        var touch = e.Pointer.Type == PointerType.Touch;
        if (touch && DayAt(e.GetPosition(this)) is { } touched)
        {
            // Not captured and not handled: if the finger slides, the page scrolls and the tap is forgotten.
            if (block is not null)
            {
                calendar.SelectCommand.Execute(block);
            }

            _drag = new Drag(block is null ? CalendarDragKind.Create : CalendarDragKind.Move, e.GetPosition(this), block, eventElement, touched.Day,
                CalendarLayout.Snap(touched.Minute - CalendarLayout.SnapMinutes / 2.0)) { IsTouch = true };
            return;
        }

        if (block is not null)
        {
            Focus();
            calendar.SelectCommand.Execute(block);
            eventElement!.Focus(NavigationMethod.Pointer);
            if (e.ClickCount == 2)
            {
                _drag = null;
                UiTasks.Observe(calendar.OpenCommand.ExecuteAsync(block));
                e.Handled = true;
                return;
            }

            if (block.IsReadOnly)
            {
                e.Handled = true;
                return;
            }

            var resize = source.FindAncestorOfType<Border>(includeSelf: true) is { } border && border.Classes.Contains("resizeHandle");
            if (calendar.IsMonth || eventElement.Classes.Contains("allDayEvent"))
            {
                if (DayAt(e.GetPosition(this)) is { } monthDay)
                {
                    _drag = new Drag(CalendarDragKind.MoveInMonth, e.GetPosition(this), block, eventElement, monthDay.Day, 0);
                    _monthCells = MonthCells();
                }
            }
            else if (DayAt(e.GetPosition(this)) is { } day)
            {
                _drag = new Drag(resize ? CalendarDragKind.Resize : CalendarDragKind.Move, e.GetPosition(this), block, eventElement, day.Day, day.Minute);
            }

            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        calendar.SelectCommand.Execute(null);
        Focus();
        if (DayAt(e.GetPosition(this)) is not { } free)
        {
            return;
        }

        if (calendar.IsMonth || free.InAllDayRow)
        {
            if (e.ClickCount == 2)
            {
                var at = calendar.At(free.Day.Date, 0);
                UiTasks.Observe(calendar.CreateAsync(at, at.AddDays(1), allDay: true));
                e.Handled = true;
            }

            return;
        }

        _drag = new Drag(CalendarDragKind.Create, e.GetPosition(this), null, null, free.Day, CalendarLayout.Snap(free.Minute - CalendarLayout.SnapMinutes / 2.0));
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_drag is not { } drag || Calendar is null)
        {
            return;
        }

        var point = e.GetPosition(this);
        if (drag.IsTouch)
        {
            if (Math.Abs(point.X - drag.Origin.X) >= DragThreshold * 3 || Math.Abs(point.Y - drag.Origin.Y) >= DragThreshold * 3)
            {
                _drag = null;
            }

            return;
        }

        if (!drag.Started)
        {
            if (Math.Abs(point.X - drag.Origin.X) < DragThreshold && Math.Abs(point.Y - drag.Origin.Y) < DragThreshold)
            {
                return;
            }

            drag.Started = true;
            drag.Element?.Classes.Add("dragging");
        }

        if (DayAt(point) is { } target)
        {
            drag.TargetDay = target.Day;
            drag.TargetMinute = target.Minute;
        }

        ShowGhost(drag);
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_drag is not { } drag || Calendar is not { } calendar)
        {
            return;
        }

        if (drag.IsTouch)
        {
            _drag = null;
            e.Handled = true;
            if (drag.Block is { } tapped)
            {
                UiTasks.Observe(calendar.OpenCommand.ExecuteAsync(tapped));
            }
            else if (calendar.IsMonth)
            {
                UiTasks.Observe(calendar.OpenDayCommand.ExecuteAsync(drag.Day.Date));
            }
            else
            {
                var at = calendar.At(drag.Day.Date, Math.Clamp(CalendarLayout.Snap(drag.Minute), 0, CalendarLayout.MinutesPerDay - 30));
                UiTasks.Observe(calendar.CreateAsync(at, at.AddMinutes(30), allDay: false));
            }

            return;
        }

        e.Pointer.Capture(null);
        EndDrag();
        e.Handled = true;
        if (!drag.Started)
        {
            if (drag.Kind == CalendarDragKind.Create)
            {
                // A click on free time: a 30-minute event there.
                var at = calendar.At(drag.Day.Date, Math.Clamp(CalendarLayout.Snap(drag.Minute), 0, CalendarLayout.MinutesPerDay - 30));
                UiTasks.Observe(calendar.CreateAsync(at, at.AddMinutes(30), allDay: false));
            }

            return;
        }

        var (start, end) = Target(calendar, drag);
        if (drag.Kind == CalendarDragKind.Create)
        {
            UiTasks.Observe(calendar.CreateAsync(start, end, allDay: false));
        }
        else if (drag.Block is { } block)
        {
            UiTasks.Observe(calendar.MoveAsync(block, start, end));
        }
    }

    /// <summary>Where the dragged event goes (<see cref="CalendarDragTarget"/>).</summary>
    private static (DateTimeOffset Start, DateTimeOffset End) Target(CalendarViewModel calendar, Drag drag) =>
        CalendarDragTarget.Compute(
            drag.Kind,
            drag.Day.Date,
            drag.Minute,
            drag.TargetDay.Date,
            drag.TargetMinute,
            drag.Block is { } block ? (block.Occurrence.Start, block.Occurrence.End) : default,
            calendar.At,
            calendar.LocalParts);

    private void ShowGhost(Drag drag)
    {
        if (Calendar is not { } calendar || drag.Kind == CalendarDragKind.MoveInMonth || DayColumns.ItemCount == 0)
        {
            HighlightMonthTarget(drag.Kind == CalendarDragKind.MoveInMonth ? drag.TargetDay : null);
            return;
        }

        var (start, end) = Target(calendar, drag);
        var day = drag.Kind == CalendarDragKind.Create ? drag.Day : drag.TargetDay;
        var dayStart = calendar.At(day.Date, 0);
        var dayEnd = calendar.At(day.Date.AddDays(1), 0);
        double top = start <= dayStart ? 0 : calendar.LocalParts(start).Minutes;
        double bottom = end >= dayEnd ? CalendarLayout.MinutesPerDay : calendar.LocalParts(end).Minutes;
        var index = calendar.Days.IndexOf(day);
        var width = DayColumns.Bounds.Width / Math.Max(1, calendar.Days.Count);
        CalendarGhost.Margin = new Thickness(index * width + 2, top * HourHeight / 60, 0, 0);
        CalendarGhost.Width = Math.Max(0, width - DayColumnPanel.RightGap - 2);
        CalendarGhost.Height = Math.Max(DayColumnPanel.MinBlockHeight, (bottom - top) * HourHeight / 60);
        CalendarGhostText.Text = calendar.GhostText(start, end);
        CalendarGhost.IsVisible = true;
    }

    // Cells of the month, gathered once when a drag starts there (not on every pointer move).
    private List<Border>? _monthCells;

    private List<Border> MonthCells() => [.. MonthWeeks.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("monthCell"))];

    private void HighlightMonthTarget(CalendarDayViewModel? day)
    {
        foreach (var cell in _monthCells ?? MonthCells())
        {
            cell.Classes.Set("dropTarget", day is not null && ReferenceEquals(cell.DataContext, day));
        }
    }

    private void EndDrag()
    {
        if (_drag?.Element is { } element)
        {
            element.Classes.Remove("dragging");
        }

        _drag = null;
        CalendarGhost.IsVisible = false;
        HighlightMonthTarget(null);
        _monthCells = null;
    }

    /// <summary>The month cells a drag looks at (tests): gathered at its start, released at its end.</summary>
    internal int CachedMonthCells => _monthCells?.Count ?? 0;

    private static Border? FindEvent(Visual source) =>
        source.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("event"));

    /// <summary>The day (and minute of the day, in the time grid) under a point of this view.</summary>
    private (CalendarDayViewModel Day, int Minute, bool InAllDayRow)? DayAt(Point point)
    {
        if (Calendar is not { } calendar)
        {
            return null;
        }

        if (calendar.IsMonth)
        {
            var cell = (_monthCells ?? MonthCells())
                .FirstOrDefault(b => b.TranslatePoint(new Point(0, 0), this) is { } at && new Rect(at, b.Bounds.Size).Contains(point));
            return cell?.DataContext is CalendarDayViewModel monthDay ? (monthDay, 0, false) : null;
        }

        if (calendar.Days.Count == 0 || DayColumns.TranslatePoint(new Point(0, 0), this) is not { } origin)
        {
            return null;
        }

        var width = DayColumns.Bounds.Width / calendar.Days.Count;
        var index = Math.Clamp((int)Math.Floor((point.X - origin.X) / width), 0, calendar.Days.Count - 1);
        if (AllDayRow.IsVisible && AllDayRow.TranslatePoint(new Point(0, 0), this) is { } row && point.Y >= row.Y && point.Y < row.Y + AllDayRow.Bounds.Height)
        {
            return (calendar.Days[index], 0, true);
        }

        var minute = Math.Clamp((point.Y - origin.Y) * 60 / HourHeight, 0, CalendarLayout.MinutesPerDay);
        return (calendar.Days[index], (int)minute, false);
    }

    /// <summary>The menu of an event: open, write to the participants (a meeting), delete.</summary>
    internal MenuFlyout ShowEventMenu(CalendarViewModel calendar, CalendarEventBlockViewModel block, Control target, bool atPointer)
    {
        var menu = (MenuFlyout)Resources["EventMenu"]!;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            (item.Command, item.IsVisible, item.IsEnabled) = item.Name switch
            {
                "EventMenuOpen" => ((System.Windows.Input.ICommand?)calendar.OpenCommand, true, true),
                "EventMenuNotify" => (calendar.NotifyCommand, block.IsMeeting, true),
                _ => (calendar.DeleteCommand, true, block.CanDelete),
            };
            item.CommandParameter = block;
        }

        menu.Placement = atPointer ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft;
        menu.ShowAt(target, showAtPointer: atPointer);
        return menu;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Calendar is not { } calendar || e.Source is TextBox)
        {
            return;
        }

        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Delete when calendar.HasSelection:
                UiTasks.Observe(calendar.DeleteCommand.ExecuteAsync(calendar.Selected));
                break;
            case Key.Enter when calendar.HasSelection:
                UiTasks.Observe(calendar.OpenCommand.ExecuteAsync(calendar.Selected));
                break;
            case Key.Apps or Key.F10 when calendar.Selected is { } selected && (e.Key == Key.Apps || shift)
                && this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => ReferenceEquals(c.DataContext, selected) && c.Classes.Contains("event")) is { } element:
                ShowEventMenu(calendar, selected, element, atPointer: false);
                e.Handled = true;
                break;
            case Key.Up when alt && calendar.HasSelection:
                UiTasks.Observe(calendar.NudgeAsync(-CalendarLayout.SnapMinutes, resize: shift));
                break;
            case Key.Down when alt && calendar.HasSelection:
                UiTasks.Observe(calendar.NudgeAsync(CalendarLayout.SnapMinutes, resize: shift));
                break;
            case Key.Left when alt && calendar.HasSelection:
                UiTasks.Observe(calendar.NudgeAsync(-CalendarLayout.MinutesPerDay, resize: false));
                break;
            case Key.Right when alt && calendar.HasSelection:
                UiTasks.Observe(calendar.NudgeAsync(CalendarLayout.MinutesPerDay, resize: false));
                break;
            case Key.PageUp:
                UiTasks.Observe(calendar.PreviousCommand.ExecuteAsync(null));
                break;
            case Key.PageDown:
                UiTasks.Observe(calendar.NextCommand.ExecuteAsync(null));
                break;
            case Key.Home when e.KeyModifiers == KeyModifiers.None:
                UiTasks.Observe(calendar.GoTodayCommand.ExecuteAsync(null));
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}

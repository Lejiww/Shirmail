// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Automation;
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
        // Reading down the day's programme folds the month to its week, to give the programme the screen.
        PhoneAgendaScroller.ScrollChanged += (_, _) =>
        {
            if (PhoneAgendaScroller.Offset.Y > AutoFoldOffset && Calendar is { IsMonthFolded: false } calendar)
            {
                calendar.ToggleMonthFoldCommand.Execute(null);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => PhoneAgendaScroller.Offset = default);
            }
        };
    }

    private CalendarViewModel? Calendar => DataContext as CalendarViewModel;

    /// <summary>A sideways slide longer than this turns the page (phone).</summary>
    private const double SwipeDistance = 70;

    /// <summary>From this width, the month shows the chosen day's programme beside it.</summary>
    internal const double DayPanelWidth = 960;

    /// <summary>The programme scrolled further than this folds the month.</summary>
    private const double AutoFoldOffset = 24;

    private Point? _swipeStart;

    /// <summary>+1 or -1 when the finger lifted after a clear sideways slide (next or previous page), else null.</summary>
    private int? TakeSwipe(Point end)
    {
        if (_swipeStart is not { } start)
        {
            return null;
        }

        _swipeStart = null;
        var (dx, dy) = (end.X - start.X, end.Y - start.Y);
        return Math.Abs(dx) >= SwipeDistance && Math.Abs(dx) > Math.Abs(dy) * 1.5 ? (dx < 0 ? 1 : -1) : null;
    }

    private bool _narrow;

    /// <summary>Width of the hour ruler on a phone, where every pixel goes to the seven days of a week.</summary>
    private const double NarrowRulerWidth = 46;

    /// <summary>
    /// Narrow (a phone): the title and the arrows on one line, the views below as one segmented control across
    /// the width; the month becomes a compact grid with the chosen day's programme (PhoneMonthView), and the
    /// week keeps its seven columns with the essentials in each block. A sideways slide turns the page.
    /// </summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var narrow = e.NewSize.Width < WelcomeView.PagedWidth;
        // The chosen day's programme goes beside the month when the month keeps room for its events.
        MonthDayPanel.IsVisible = e.NewSize.Width >= DayPanelWidth;
        if (narrow)
        {
            SizeSegments(e.NewSize.Width);
        }

        if (narrow == _narrow)
        {
            return;
        }

        _narrow = narrow;
        Classes.Set("narrow", narrow);
        CalendarToolbar.RowDefinitions = narrow ? new RowDefinitions("Auto,Auto") : new RowDefinitions();
        // Phone: the title takes what the buttons leave, and is shortened rather than squeezing them.
        CalendarToolbar.ColumnDefinitions = narrow ? new ColumnDefinitions("*,Auto,Auto") : new ColumnDefinitions("Auto,Auto,Auto,*,Auto");
        Grid.SetColumn(CalendarTitle, narrow ? 0 : 2);
        Grid.SetColumnSpan(CalendarTitle, 1);
        // Phone: the month, Today's square and the arrows on the first line; the three views across the second.
        Grid.SetColumn(CalendarTodayButton, narrow ? 1 : 0);
        Grid.SetColumn(CalendarNavigation, narrow ? 2 : 1);
        Grid.SetColumn(CalendarModes, narrow ? 0 : 4);
        Grid.SetColumnSpan(CalendarModes, narrow ? 3 : 1);
        Grid.SetRow(CalendarModes, narrow ? 1 : 0);
        CalendarTodayButton.Margin = narrow ? new Thickness(8, 0, 6, 0) : new Thickness(0, 0, 12, 0);
        CalendarNavigation.Margin = narrow ? default : new Thickness(0, 0, 14, 0);
        CalendarModes.Margin = narrow ? new Thickness(0, 12, 0, 0) : default;
        CalendarModes.HorizontalAlignment = narrow ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Right;
        CalendarToolbar.Margin = narrow ? new Thickness(16, 10, 12, 10) : new Thickness(20, 14, 16, 12);
        CalendarWorkWeekButton.IsVisible = !narrow;
        ShowTodayButton();
        MonthView.IsVisible = !narrow;
        PhoneMonthView.IsVisible = narrow;
        if (Calendar is { } page)
        {
            page.ListsWeek = narrow;
        }
        if (narrow)
        {
            Resources["Width.Calendar.Ruler"] = new GridLength(NarrowRulerWidth);
            SizeSegments(e.NewSize.Width);
        }
        else
        {
            Resources.Remove("Width.Calendar.Ruler");
            foreach (var segment in Segments)
            {
                segment.Width = double.NaN;
            }
        }

        ShowNarrowMode();
    }

    private object? _todayText;


    /// <summary>On a phone, Today is a small square with today's day number: the three views keep their names whole.</summary>
    private void ShowTodayButton()
    {
        _todayText ??= CalendarTodayButton.Content;
        if (!_narrow || Calendar is not { } calendar)
        {
            CalendarTodayButton.Content = _todayText;
            CalendarTodayButton.Classes.Set("todaySquare", false);
            return;
        }

        CalendarTodayButton.Classes.Set("todaySquare", true);
        CalendarTodayButton.Content = new TextBlock { Text = calendar.Today.Day.ToString(System.Globalization.CultureInfo.CurrentCulture) };
        if (_todayText is string name)
        {
            AutomationProperties.SetName(CalendarTodayButton, name);
        }
    }

    private Button[] Segments => [CalendarDayButton, CalendarWeekButton, CalendarMonthButton];

    /// <summary>Day, week and month share the width of the phone equally.</summary>
    private void SizeSegments(double width)
    {
        // The views' row: the toolbar's margins, then the control's padding and the gaps between segments.
        var each = Math.Max(0, (width - 28 - 3 * 2 - 6) / 3);
        foreach (var segment in Segments)
        {
            segment.Width = each;
        }
    }

    private CalendarViewModel? _watched;

    /// <summary>Another day chosen: its programme is read from the top.</summary>
    private void OnCalendarChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalendarViewModel.SelectedDate))
        {
            PhoneAgendaScroller.Offset = default;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnCalendarChanged;
            _watched.Days.CollectionChanged -= OnDaysChanged;
        }

        _watched = Calendar;
        ShowTodayButton();
        if (_watched is not null)
        {
            _watched.PropertyChanged += OnCalendarChanged;
            _watched.Days.CollectionChanged += OnDaysChanged;
            _watched.ListsWeek = _narrow;
        }

        ShowNarrowMode();
    }

    private bool _weekScrollPending;

    /// <summary>The week list opens on today when today is in it, else on its first day.</summary>
    private void OnDaysChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_weekScrollPending)
        {
            return;
        }

        _weekScrollPending = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _weekScrollPending = false;
            if (Calendar is not { ShowsWeekList: true } calendar)
            {
                return;
            }

            var today = calendar.Days.ToList().FindIndex(d => d.IsToday);
            var top = 0.0;
            if (today > 0 && WeekListDays.ContainerFromIndex(today) is { } day && day.TranslatePoint(default, WeekListDays) is { } at)
            {
                top = at.Y;
            }

            PhoneWeekList.Offset = new Vector(0, top);
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void ShowNarrowMode()
    {
        if (_narrow && Calendar is { IsWorkWeek: true })
        {
            UiTasks.Observe(Calendar!.ShowModeCommand.ExecuteAsync(CalendarPeriod.Week));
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

        if (_narrow)
        {
            _swipeStart = e.GetPosition(this);
            if (calendar.IsMonth)
            {
                return; // The phone's month is made of buttons only.
            }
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
            if (calendar.IsMonth && DayAt(e.GetPosition(this)) is { } eventDay && !eventDay.Day.IsOtherMonth)
            {
                UiTasks.Observe(calendar.SelectDateCommand.ExecuteAsync(eventDay.Day.Date));
            }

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

        if (calendar.IsMonth && e.ClickCount == 1 && !free.Day.IsOtherMonth)
        {
            // A click on a day shows its programme beside the month.
            UiTasks.Observe(calendar.SelectDateCommand.ExecuteAsync(free.Day.Date));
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
        if (TakeSwipe(e.GetPosition(this)) is { } step && Calendar is { } swiped)
        {
            _drag = null;
            e.Handled = true;
            UiTasks.Observe(step > 0 ? swiped.NextCommand.ExecuteAsync(null) : swiped.PreviousCommand.ExecuteAsync(null));
            return;
        }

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

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Calendar;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Where a drag in the calendar puts an event, and what a drag in the month view keeps meanwhile.</summary>
public sealed class CalendarDragUiTests
{
    private static readonly DateOnly Monday = new(2026, 10, 19);

    // A plain UTC calendar: the minute of the day is the minute of the instant.
    private static DateTimeOffset At(DateOnly date, int minutes) => new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddMinutes(minutes);

    private static (DateOnly, int) Parts(DateTimeOffset instant) => (DateOnly.FromDateTime(instant.UtcDateTime), (int)instant.UtcDateTime.TimeOfDay.TotalMinutes);

    private static (DateTimeOffset, DateTimeOffset) Meeting => (At(Monday, 9 * 60), At(Monday, 10 * 60));

    [Fact]
    public void Moving_keeps_the_length_and_snaps_to_the_quarter_hour()
    {
        var (start, end) = CalendarDragTarget.Compute(CalendarDragKind.Move, Monday, 9 * 60 + 10, Monday.AddDays(2), 11 * 60 + 17, Meeting, At, Parts);
        Assert.Equal(At(Monday.AddDays(2), 11 * 60), start);
        Assert.Equal(TimeSpan.FromHours(1), end - start);
    }

    [Fact]
    public void Moving_in_the_month_changes_the_day_only()
    {
        var (start, end) = CalendarDragTarget.Compute(CalendarDragKind.MoveInMonth, Monday, 0, Monday.AddDays(9), 0, Meeting, At, Parts);
        Assert.Equal(At(Monday.AddDays(9), 9 * 60), start);
        Assert.Equal(At(Monday.AddDays(9), 10 * 60), end);
    }

    [Fact]
    public void Resizing_moves_the_end_and_never_below_a_quarter_hour()
    {
        Assert.Equal((At(Monday, 9 * 60), At(Monday, 11 * 60 + 30)), CalendarDragTarget.Compute(CalendarDragKind.Resize, Monday, 600, Monday, 11 * 60 + 28, Meeting, At, Parts));
        Assert.Equal((At(Monday, 9 * 60), At(Monday, 9 * 60 + 15)), CalendarDragTarget.Compute(CalendarDragKind.Resize, Monday, 600, Monday, 8 * 60, Meeting, At, Parts));
    }

    [Fact]
    public void Creating_covers_the_dragged_time_in_either_direction()
    {
        Assert.Equal((At(Monday, 14 * 60), At(Monday, 15 * 60 + 30)), CalendarDragTarget.Compute(CalendarDragKind.Create, Monday, 14 * 60, Monday, 15 * 60 + 29, default, At, Parts));
        Assert.Equal((At(Monday, 13 * 60), At(Monday, 14 * 60 + 15)), CalendarDragTarget.Compute(CalendarDragKind.Create, Monday, 14 * 60, Monday, 13 * 60 + 2, default, At, Parts));
    }

    [AvaloniaFact]
    public void The_fallback_hour_height_is_the_token()
    {
        using var harness = new UiHarness();
        Assert.True(Avalonia.Application.Current!.TryGetResource("Size.Calendar.Hour", null, out var token));
        Assert.Equal(DayColumnPanel.DefaultHourHeight, (double)token!);
    }

    [AvaloniaFact]
    public void A_drag_in_the_month_gathers_the_cells_once_and_lets_them_go_at_the_end()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 860);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        var page = shell.CalendarPage!;
        var calendar = UiHarness.Run(() => harness.CalendarStore.ListCalendarsAsync(CancellationToken.None))[0].Id;
        var item = new CalendarEvent
        {
            CalendarId = calendar,
            Uid = CalendarEvent.NewUid(),
            Title = "Workshop",
            Start = page.At(page.Today, 14 * 60),
            End = page.At(page.Today, 15 * 60),
            TimeZone = "UTC",
        };
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(item, CancellationToken.None));
        page.Mode = CalendarPeriod.Month;
        UiHarness.Run(() => page.RefreshAsync(CancellationToken.None));
        UiHarness.Pump();
        var view = UiHarness.Find<CalendarView>(window, "CalendarPageView");
        var element = view.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("event") && b.DataContext is CalendarEventBlockViewModel { Title: "Workshop" });
        var point = element.TranslatePoint(new Point(10, element.Bounds.Height / 2), window)!.Value;

        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        UiHarness.Pump();
        Assert.True(view.CachedMonthCells >= 28);
        window.MouseMove(point + new Vector(0, 40), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        UiHarness.Pump();
        Assert.True(view.CachedMonthCells >= 28);
        window.MouseUp(point + new Vector(0, 40), Avalonia.Input.MouseButton.Left);
        UiHarness.Pump();
        Assert.Equal(0, view.CachedMonthCells);
        window.Close();
    }
}

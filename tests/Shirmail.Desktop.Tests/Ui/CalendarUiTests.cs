// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Calendar;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The calendar page: views, events laid out, created, moved, series and undo.</summary>
public sealed class CalendarUiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (UiHarness Harness, ShellViewModel Shell, Window Window) Open(int width = 1500)
    {
        var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: width, height: 860);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        return (harness, shell, window);
    }

    private static CalendarEvent Event(CalendarId calendar, DateTimeOffset start, int minutes, string title, string? rule = null) => new()
    {
        CalendarId = calendar,
        Uid = CalendarEvent.NewUid(),
        Title = title,
        Start = start,
        End = start.AddMinutes(minutes),
        TimeZone = "UTC",
        RecurrenceRule = rule,
    };

    private static void Seed(UiHarness harness, CalendarViewModel page)
    {
        var calendar = UiHarness.Run(() => harness.CalendarStore.ListCalendarsAsync(CancellationToken.None))[0].Id;
        var monday = page.At(CalendarLayout.StartOfWeek(page.Today, System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek), 0);
        var events = new[]
        {
            Event(calendar, page.At(page.Today, 9 * 60), 30, "Stand-up", "FREQ=DAILY;COUNT=10"),
            Event(calendar, page.At(page.Today, 10 * 60), 90, "Design review") with { Location = "Room 2" },
            Event(calendar, page.At(page.Today, 10 * 60 + 30), 60, "Call with Sam"),
            Event(calendar, page.At(page.Today.AddDays(1), 14 * 60), 120, "Workshop"),
            Event(calendar, CalendarLayout.DateInstant(page.Today), 24 * 60, "Conference") with { IsAllDay = true },
            Event(calendar, monday.AddHours(13), 45, "Lunch"),
        };
        foreach (var item in events)
        {
            UiHarness.Run(() => harness.CalendarEvents.SaveAsync(item, CancellationToken.None));
        }

        UiHarness.Pump();
    }

    [AvaloniaFact]
    public void On_a_phone_the_month_shows_the_chosen_day_as_a_timeline_and_folds_to_its_week()
    {
        var (harness, shell, main) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        Seed(harness, page);
        // The calendar page alone, as wide as a phone.
        var window = new Window { Width = 400, Height = 860, Content = new Shirmail.Desktop.Views.CalendarView { DataContext = page } };
        window.Show();
        UiHarness.Pump();
        var calendar = UiHarness.Run(() => harness.CalendarStore.ListCalendarsAsync(CancellationToken.None))[0].Id;
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(Event(calendar, page.At(page.Today, 15 * 60), 60, "Retro"), CancellationToken.None));
        UiHarness.Run(() => page.ShowModeCommand.ExecuteAsync(CalendarPeriod.Month));
        UiHarness.Pump();

        Assert.True(UiHarness.Find<Grid>(window, "PhoneMonthView").IsVisible);
        Assert.False(UiHarness.Find<Grid>(window, "MonthView").IsVisible);
        Assert.Equal(page.Today, page.SelectedDate);
        var today = page.Weeks.SelectMany(w => w.Days).Single(d => d.IsToday);
        Assert.True(today.IsSelectedDay);
        Assert.Equal(4, today.Load.Count); // five events: the bar is full

        // The programme: the whole day first, then the events in order, the long free time between them.
        var lines = page.Agenda.Select(e => e.IsFree ? e.FreeText : e.Event!.Title).ToList();
        Assert.Equal(["Conference", "Stand-up", "Design review", "Call with Sam", "Free · 3 h 30", "Retro"], lines);
        Assert.Equal("5 events", page.AgendaSummary);
        Assert.True(page.Agenda[0].IsAllDay);
        UiHarness.Capture(window, "calendar-phone-month");

        UiHarness.Run(() => page.SelectDateCommand.ExecuteAsync(page.Today.AddDays(1)));
        if (page.Today.AddDays(1).Month == page.Today.Month)
        {
            Assert.Contains(page.Agenda, e => e.Event?.Title == "Workshop");
        }

        UiHarness.Run(() => page.SelectDateCommand.ExecuteAsync(page.Today));
        page.ToggleMonthFoldCommand.Execute(null);
        Assert.Single(page.Weeks, w => w.IsShown);
        UiHarness.Pump();
        UiHarness.Capture(window, "calendar-phone-folded");

        var app = Avalonia.Application.Current!;
        var previous = app.RequestedThemeVariant;
        try
        {
            app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            page.ToggleMonthFoldCommand.Execute(null);
            UiHarness.Settle(150);
            UiHarness.Capture(window, "calendar-phone-month-dark");
        }
        finally
        {
            app.RequestedThemeVariant = previous;
        }

        // The week keeps its seven columns on a phone.
        UiHarness.Run(() => page.ShowModeCommand.ExecuteAsync(CalendarPeriod.Week));
        UiHarness.Pump();
        Assert.Equal(7, page.Days.Count);
        Assert.True(UiHarness.Find<Button>(window, "CalendarWeekButton").IsVisible);
        UiHarness.Capture(window, "calendar-phone-week");
    }

    [AvaloniaFact]
    public void The_week_shows_events_side_by_side_and_whole_days_on_top()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        Assert.True(shell.IsCalendarShown);
        Assert.Single(page.Calendars); // the account got its calendar
        Seed(harness, page);
        var family = UiHarness.Run(() => harness.CalendarStore.SaveCalendarAsync(new CalendarInfo(default, null, "Family", CalendarSource.Local) { Color = 3 }, CancellationToken.None));
        var monday = page.At(CalendarLayout.StartOfWeek(page.Today, System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek), 16 * 60);
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(Event(family.Id, monday, 120, "School pickup"), CancellationToken.None));
        UiHarness.Run(() => page.LoadAsync(Ct));

        // The list says whose calendar it is, its name below.
        Assert.Equal([("helene@example.org", "On this computer"), ("Family", "On this computer")], page.Calendars.Select(c => (c.Owner, c.Subtitle)));
        Assert.Equal(7, page.Days.Count);
        var today = page.Days.Single(d => d.IsToday);
        var review = today.Events.Single(b => b.Title == "Design review");
        var call = today.Events.Single(b => b.Title == "Call with Sam");
        Assert.Equal((0, 2), (review.Column, review.Columns));
        Assert.Equal((1, 2), (call.Column, call.Columns));
        Assert.True(today.Events.Single(b => b.Title == "Stand-up").IsRecurring);
        // Every block says whose it is: the badge, the line when there is room, the tooltip.
        Assert.Equal("H", review.OwnerInitial);
        Assert.Contains("helene@example.org · On this computer", review.Details, StringComparison.Ordinal);
        var pickup = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "School pickup");
        Assert.True(pickup.ShowCalendar);
        Assert.Equal(("F", "Family · On this computer", "Brush.Avatar.3"), (pickup.OwnerInitial, pickup.CalendarText, pickup.ColorKey));
        Assert.Equal("Conference", Assert.Single(today.AllDay).Title);
        Assert.True(page.HasAllDayEvents);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ScrollViewer>(window, "TimeScroller").Offset.Y > 0); // opens on the morning
        UiHarness.Capture(window, "calendar-week");

        var app = Avalonia.Application.Current!;
        var previous = app.RequestedThemeVariant;
        try
        {
            app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            UiHarness.Settle(150);
            UiHarness.Capture(window, "calendar-week-dark");
        }
        finally
        {
            app.RequestedThemeVariant = previous;
        }

        UiHarness.Run(() => page.ShowModeCommand.ExecuteAsync(CalendarPeriod.Month));
        Assert.Equal(6, page.Weeks.Count);
        Assert.Contains(page.Weeks.SelectMany(w => w.Days).Single(d => d.Date == page.Today).Events, b => b.Title == "Conference");
        // Beside the month on a wide screen: the chosen day's programme, today at first.
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Border>(window, "MonthDayPanel").IsVisible);
        Assert.Equal(page.Today, page.SelectedDate);
        Assert.Contains(page.Agenda, e => e.Event?.Title == "Design review");
        UiHarness.Capture(window, "calendar-month");

        UiHarness.Run(() => page.ShowModeCommand.ExecuteAsync(CalendarPeriod.Day));
        Assert.Single(page.Days);
        UiHarness.Capture(window, "calendar-day");

        shell.ShowMailCommand.Execute(null);
        Assert.True(UiHarness.Find<Grid>(window, "ContentGrid").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_new_event_is_filled_in_saved_and_can_be_undone()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        var start = page.At(page.Today, 15 * 60);

        var creating = page.CreateAsync(start, start.AddMinutes(30), allDay: false);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);
        UiHarness.Capture(window, "calendar-editor");
        Assert.Equal(15 * 60, editor.StartTime!.Minutes);
        Assert.Equal(15 * 60 + 30, editor.EndTime!.Minutes);

        // The end follows the start, keeping the length.
        editor.StartTime = editor.TimeSlots.Single(s => s.Minutes == 16 * 60);
        Assert.Equal(16 * 60 + 30, editor.EndTime!.Minutes);
        editor.Subject = "Dentist";
        editor.Location = "Rue de la Paix";
        editor.SelectedRepeat = editor.RepeatOptions.Single(o => o.Value == RepeatKind.Weekly);
        UiHarness.Run(() => editor.SaveCommand.ExecuteAsync(null));
        UiHarness.Run(() => creating);
        UiHarness.Pump();

        Assert.Null(shell.Overlay);
        var block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Dentist");
        Assert.Equal(page.At(page.Today, 16 * 60), block.Occurrence.Start);
        Assert.StartsWith("FREQ=WEEKLY;BYDAY=", block.Occurrence.Event.RecurrenceRule, StringComparison.Ordinal);
        Assert.NotNull(shell.Undo);

        shell.Undo!.UndoCommand.Execute(null);
        UiHarness.WaitUntil(() => !page.Days.SelectMany(d => d.Events).Any(b => b.Title == "Dentist"), "event created then undone");
        window.Close();
    }

    [AvaloniaFact]
    public void A_narrow_week_is_a_list_of_days_with_their_events()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        // The width of a phone (the window of a computer does not go that narrow).
        window.MinWidth = 0;
        window.Width = 400;
        shell.OnWidthChanged(400);
        Seed(harness, page);
        UiHarness.Run(() => page.ShowModeCommand.ExecuteAsync(CalendarPeriod.Week));
        UiHarness.Pump();

        Assert.True(page.ShowsWeekList);
        Assert.False(UiHarness.Find<Grid>(window, "TimeGridView").IsVisible);
        Assert.True(UiHarness.Find<ScrollViewer>(window, "PhoneWeekList").IsVisible);
        var today = page.Days.Single(d => d.IsToday);
        Assert.Equal(["Conference", "Stand-up", "Design review", "Call with Sam"], today.Listed.Select(b => b.Title).ToArray()[..4]);
        UiHarness.Capture(window, "calendar-week-narrow");

        // A free day adds an event on that day.
        var free = page.Days.First(d => !d.HasListed);
        var creating = page.NewEventOnDateCommand.ExecuteAsync(free.Date);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);
        Assert.Equal(free.Date.ToDateTime(TimeOnly.MinValue), editor.StartDate);
        editor.CancelCommand.Execute(null);
        UiHarness.Run(() => creating);

        window.Width = 1500;
        UiHarness.Pump();
        Assert.False(page.ShowsWeekList);
        Assert.True(UiHarness.Find<Grid>(window, "TimeGridView").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_new_event_from_the_month_is_on_the_day_chosen()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        UiHarness.Run(() => page.ShowModeCommand.ExecuteAsync(CalendarPeriod.Month));
        var chosen = page.Today.Day < 20 ? page.Today.AddDays(3) : page.Today.AddDays(-3);
        UiHarness.Run(() => page.SelectDateCommand.ExecuteAsync(chosen));

        var creating = page.NewEventCommand.ExecuteAsync(null);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);
        Assert.Equal(chosen.ToDateTime(TimeOnly.MinValue), editor.StartDate);
        Assert.Equal(9 * 60, editor.StartTime!.Minutes);
        editor.CancelCommand.Execute(null);
        UiHarness.Run(() => creating);
        window.Close();
    }

    [AvaloniaFact]
    public void A_time_to_the_minute_is_kept_and_saved()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        var start = page.At(page.Today, 15 * 60);
        var creating = page.CreateAsync(start, start.AddMinutes(30), allDay: false);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);

        editor.StartClock = new TimeSpan(10, 37, 0);
        Assert.Equal(10 * 60 + 37, editor.StartTime!.Minutes);
        Assert.Contains(editor.StartTime, editor.TimeSlots);
        Assert.Equal(new TimeSpan(11, 7, 0), editor.EndClock);
        editor.StartClock = null; // a picker cleared: the time stays
        Assert.Equal(10 * 60 + 37, editor.StartTime!.Minutes);

        editor.Subject = "Odd time";
        UiHarness.Run(() => editor.SaveCommand.ExecuteAsync(null));
        UiHarness.Run(() => creating);
        UiHarness.Pump();
        var block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Odd time");
        Assert.Equal(page.At(page.Today, 10 * 60 + 37), block.Occurrence.Start);
        window.Close();
    }

    [AvaloniaFact]
    public void The_editor_sets_the_length_and_the_reminder_in_one_click_and_says_what_the_time_overlaps()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        Seed(harness, page);
        var start = page.At(page.Today, 10 * 60);

        var creating = page.CreateAsync(start, start.AddMinutes(60), allDay: false);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);
        Assert.True(editor.DurationChips.Single(c => c.Value == 60).IsSelected);
        Assert.Equal("Lasts 1 h", editor.DurationText);
        Assert.Equal("Overlaps 2 events", editor.ConflictText);
        Assert.True(editor.UseCalendarPills); // few calendars: pills; more go in a list
        Assert.False(editor.UseCalendarList);

        // A length in one click: the end follows, and the overlap is told again.
        editor.SetDurationCommand.Execute(editor.DurationChips.Single(c => c.Value == 15));
        Assert.Equal(10 * 60 + 15, editor.EndTime!.Minutes);
        Assert.Equal("Overlaps “Design review” at 10:00 AM", editor.ConflictText);
        editor.StartTime = editor.TimeSlots.Single(s => s.Minutes == 13 * 60);
        Assert.False(editor.HasConflict);
        Assert.Equal(13 * 60 + 15, editor.EndTime!.Minutes);

        // Reminders among chips, as many as wanted, and one's own; "None" takes them all away.
        Assert.Equal([15], editor.Reminders);
        editor.ChooseReminderCommand.Execute(editor.ReminderChips.Single(c => c.Text == "1 h"));
        Assert.Equal([15, 60], editor.Reminders);
        Assert.True(editor.ReminderChips.Single(c => c.Value == 60).IsSelected);
        editor.ChooseReminderCommand.Execute(editor.ReminderChips.Single(c => c.Value == 15));
        Assert.Equal([60], editor.Reminders);
        editor.ChooseReminderCommand.Execute(editor.ReminderChips.Single(c => c.Value < 0));
        Assert.Empty(editor.Reminders);
        Assert.True(editor.ReminderChips.Single(c => c.Value < 0).IsSelected);
        editor.StartOwnReminderCommand.Execute(null);
        editor.OwnReminderAmount = 3;
        editor.OwnReminderUnit = editor.OwnReminderUnits.Single(u => u.Value == 1440);
        editor.AddOwnReminderCommand.Execute(null);
        editor.OwnReminderAmount = 40;
        editor.AddOwnReminderCommand.Execute(null);
        Assert.True(editor.HasError); // longer than four weeks
        editor.OwnReminderAmount = 20;
        editor.OwnReminderUnit = editor.OwnReminderUnits.Single(u => u.Value == 1);
        editor.AddOwnReminderCommand.Execute(null);
        Assert.False(editor.HasError);
        Assert.Contains(editor.ReminderChips, c => c.Text == "3 days" && c.IsSelected);
        editor.ChooseReminderCommand.Execute(editor.ReminderChips.Single(c => c.Value == 60));
        Assert.Equal([20, 60, 3 * 1440], editor.Reminders);
        Assert.False(editor.ShowLocation);
        Assert.False(editor.ShowEndDate);
        editor.AddLocationCommand.Execute(null);
        Assert.True(editor.ShowLocation);
        Assert.False(editor.CanAddLocation);
        editor.ToggleEndDateCommand.Execute(null);
        Assert.True(editor.ShowEndDate);
        editor.Subject = "Planning";
        editor.Location = "Room 4";
        UiHarness.Pump();
        UiHarness.Capture(window, "calendar-editor-quick");

        var app = Avalonia.Application.Current!;
        var previous = app.RequestedThemeVariant;
        try
        {
            app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            UiHarness.Settle(150);
            UiHarness.Capture(window, "calendar-editor-dark");
        }
        finally
        {
            app.RequestedThemeVariant = previous;
        }

        UiHarness.Run(() => editor.SaveCommand.ExecuteAsync(null));
        UiHarness.Run(() => creating);
        var saved = UiHarness.Run(() => harness.CalendarStore.ListCalendarsAsync(CancellationToken.None));
        Assert.NotEmpty(saved);
        Assert.Null(shell.Overlay);
        var planning = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Planning").Occurrence.Event;
        Assert.Equal([TimeSpan.FromMinutes(20), TimeSpan.FromHours(1), TimeSpan.FromDays(3)], planning.Reminders);
        window.Close();
    }

    [AvaloniaFact]
    public void Quick_clicks_on_a_calendar_box_are_saved_one_after_the_other_and_end_as_shown()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var item = shell.CalendarPage!.Calendars[0];

        item.IsVisible = false;
        item.IsVisible = true;
        item.IsVisible = false;
        UiHarness.WaitUntil(() => item.Calendar.IsVisible == item.IsVisible, "last click saved");
        UiHarness.Settle(200);

        Assert.False(item.IsVisible);
        Assert.False(item.Calendar.IsVisible);
        Assert.False(UiHarness.Run(() => harness.Calendar.Queries.ListCalendarsAsync(CancellationToken.None)).Single(c => c.Id == item.Calendar.Id).IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_missing_date_or_time_says_what_is_missing()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        var start = page.At(page.Today, 15 * 60);
        var creating = page.CreateAsync(start, start.AddMinutes(30), allDay: false);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);

        editor.EndTime = null;
        UiHarness.Run(() => editor.SaveCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["event.problem.NoTime"], editor.ErrorText);

        editor.StartDate = null;
        UiHarness.Run(() => editor.SaveCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["event.problem.NoDate"], editor.ErrorText);
        Assert.Same(editor, shell.Overlay);
        editor.CancelCommand.Execute(null);
        UiHarness.Run(() => creating);
        window.Close();
    }

    [AvaloniaFact]
    public void A_problem_is_said_and_the_editor_stays_open()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        var start = page.At(page.Today, 15 * 60);
        var creating = page.CreateAsync(start, start.AddMinutes(30), allDay: false);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);

        editor.EndDate = editor.StartDate!.Value.AddDays(-1);
        UiHarness.Run(() => editor.SaveCommand.ExecuteAsync(null));

        Assert.True(editor.HasError);
        Assert.Equal("The end must be after the start.", editor.ErrorText);
        Assert.Same(editor, shell.Overlay);
        editor.CancelCommand.Execute(null);
        UiHarness.Run(() => creating);
        Assert.Null(shell.Overlay);
        window.Close();
    }

    [AvaloniaFact]
    public void Moving_one_date_of_a_series_asks_then_moves_only_that_date()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        Seed(harness, page);
        UiHarness.Run(() => page.RefreshAsync(Ct));
        UiHarness.Run(() => page.ShowModeCommand.ExecuteAsync(CalendarPeriod.Day));
        var standUp = page.Days.Single().Events.Single(b => b.Title == "Stand-up");

        var moving = page.MoveAsync(standUp, standUp.Occurrence.Start.AddHours(2), standUp.Occurrence.End.AddHours(2));
        UiHarness.Pump();
        var question = Assert.IsType<SeriesScopeViewModel>(shell.Overlay);
        UiHarness.Capture(window, "calendar-series-question");
        question.ThisOccurrenceCommand.Execute(null);
        Assert.True(UiHarness.Run(() => moving));
        UiHarness.Pump();

        var moved = page.Days.Single().Events.Single(b => b.Title == "Stand-up");
        Assert.Equal(11 * 60, moved.StartMinute);
        Assert.Same(moved, page.Selected); // the moved event stays selected

        // The next day of the series did not move.
        UiHarness.Run(() => page.NextCommand.ExecuteAsync(null));
        var tomorrow = page.Days.Single().Events.Single(b => b.Title == "Stand-up");
        Assert.Equal(9 * 60, tomorrow.StartMinute);

        // Cancelling the question changes nothing.
        var cancelled = page.MoveAsync(tomorrow, tomorrow.Occurrence.Start.AddHours(1), tomorrow.Occurrence.End.AddHours(1));
        UiHarness.Pump();
        Assert.IsType<SeriesScopeViewModel>(shell.Overlay).CancelCommand.Execute(null);
        Assert.False(UiHarness.Run(() => cancelled));
        Assert.Equal(9 * 60, page.Days.Single().Events.Single(b => b.Title == "Stand-up").StartMinute);
        window.Close();
    }

    [AvaloniaFact]
    public void A_reminder_shows_a_toast_and_a_discreet_system_notification()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        var calendar = page.Calendars[0].Calendar.Id;
        var start = harness.Time.GetUtcNow().AddMinutes(20);
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(Event(calendar, start, 60, "Dentist") with { Location = "Rue de la Paix", Reminders = [TimeSpan.FromMinutes(15)] }, CancellationToken.None));
        UiHarness.Run(() => shell.CheckRemindersAsync(CancellationToken.None)); // first check: from now on
        Assert.Null(shell.Toast);

        harness.Time.Advance(TimeSpan.FromMinutes(6));
        UiHarness.Run(() => shell.CheckRemindersAsync(CancellationToken.None));

        Assert.Equal("Dentist", shell.Toast!.Title);
        Assert.Equal("Reminder", shell.Toast.Caption);
        Assert.Contains("Rue de la Paix", shell.Toast.Message, StringComparison.Ordinal);
        UiHarness.Pump();
        Assert.Equal(7, page.Days.Count); // refreshed once, on the UI thread, after the event was saved
        Assert.Equal(7, page.MiniMonth.WeekdayNames.Count);
        UiHarness.Capture(window, "calendar-reminder");
        // Titled by the calendar's account; the time only by default, never the title (lock screens).
        UiHarness.WaitUntil(() => harness.Notifier.Shown.Count == 1, "reminder notification");
        var (title, body) = Assert.Single(harness.Notifier.Shown);
        Assert.Equal("helene@example.org", title);
        Assert.DoesNotContain("Dentist", body, StringComparison.Ordinal);
        Assert.StartsWith("Event · Today at ", body, StringComparison.Ordinal);

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        UiHarness.Run(() => shell.CheckRemindersAsync(CancellationToken.None));
        Assert.Single(harness.Notifier.Shown);
        window.Close();
    }

    [AvaloniaFact]
    public void A_right_click_on_an_event_opens_its_menu_and_delete_removes_it()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        Seed(harness, page);
        UiHarness.Run(() => page.RefreshAsync(CancellationToken.None));
        UiHarness.Pump();
        var view = UiHarness.Find<Views.CalendarView>(window, "CalendarPageView");
        var element = view.GetVisualDescendants().OfType<Border>()
            .First(b => b.Classes.Contains("timedEvent") && b.DataContext is CalendarEventBlockViewModel { Title: "Design review" });

        var point = element.TranslatePoint(new Point(20, 12), window)!.Value;
        window.MouseDown(point, Avalonia.Input.MouseButton.Right);
        window.MouseUp(point, Avalonia.Input.MouseButton.Right);
        UiHarness.Pump();

        var menu = (MenuFlyout)view.Resources["EventMenu"]!;
        Assert.True(menu.IsOpen);
        Assert.Equal("Design review", page.Selected?.Title);
        var items = menu.Items.OfType<MenuItem>().ToList();
        Assert.Equal(["Open", "Delete"], items.Where(i => i.IsVisible).Select(i => i.Header as string));
        UiHarness.Capture(window, "calendar-event-menu");

        var delete = items.Single(i => i.Name == "EventMenuDelete");
        delete.Command!.Execute(delete.CommandParameter);
        menu.Hide();
        UiHarness.WaitUntil(() => !page.Days.SelectMany(d => d.Events).Any(b => b.Title == "Design review"), "event deleted");
        Assert.DoesNotContain(
            UiHarness.Run(() => harness.CalendarStore.ListEventsAsync([page.Calendars[0].Calendar.Id], page.At(page.Today, 0), page.At(page.Today.AddDays(3), 0), CancellationToken.None)),
            e => e.Title == "Design review");
        window.Close();
    }

    [AvaloniaFact]
    public void Navigation_moves_by_the_period_shown()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        var first = page.Days[0].Date;

        UiHarness.Run(() => page.NextCommand.ExecuteAsync(null));
        Assert.Equal(first.AddDays(7), page.Days[0].Date);
        UiHarness.Run(() => page.ShowModeCommand.ExecuteAsync(CalendarPeriod.WorkWeek));
        Assert.Equal(5, page.Days.Count);
        Assert.Equal(DayOfWeek.Monday, page.Days[0].Date.DayOfWeek);
        UiHarness.Run(() => page.GoTodayCommand.ExecuteAsync(null));
        Assert.Equal(page.Today, page.Anchor);
        Assert.Contains(page.MiniMonth.Days, d => d.IsToday);
        window.Close();
    }

    [AvaloniaFact]
    public void The_header_search_finds_events_and_a_result_opens_its_day()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        var calendar = page.Calendars[0].Calendar.Id;
        var next = page.At(page.Today.AddDays(9), 14 * 60);
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(Event(calendar, next, 60, "Réunion budget") with { Location = "Salle 2" }, CancellationToken.None));
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(Event(calendar, page.At(page.Today.AddDays(-20), 9 * 60), 30, "Budget call"), CancellationToken.None));
        UiHarness.Pump();

        var box = UiHarness.Find<TextBox>(window, "CalendarSearchBox");
        Assert.True(box.IsVisible);
        Assert.False(UiHarness.Find<TextBox>(window, "SearchBox").IsVisible);
        box.Focus();
        window.KeyTextInput("budget");
        UiHarness.WaitUntil(() => page.SearchResults.Count == 2, "events found");
        UiHarness.Run(() => page.SearchTask);
        UiHarness.Pump();
        Assert.Equal(["Réunion budget", "Budget call"], page.SearchResults.Select(r => r.Title));
        Assert.False(page.SearchResults[0].IsPast);
        Assert.True(page.SearchResults[1].IsPast);
        Assert.True(UiHarness.Find<Border>(window, "CalendarSearchResults").IsVisible);
        UiHarness.Capture(window, "calendar-search");

        UiHarness.Run(() => page.OpenSearchResultCommand.ExecuteAsync(page.SearchResults[0]));
        UiHarness.Pump();
        Assert.False(page.IsSearching);
        Assert.Equal(string.Empty, box.Text);
        Assert.Equal("Réunion budget", page.Selected?.Title);

        window.KeyTextInput("nothing like this");
        UiHarness.WaitUntil(() => page.HasNoSearchResults, "nothing found");
        Assert.True(UiHarness.Find<TextBlock>(window, "CalendarSearchEmpty").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_calendar_is_exported_to_an_ics_file_and_imported_into_another_with_undo()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = shell.CalendarPage!;
        var source = page.Calendars[0];
        var start = page.At(page.Today, 10 * 60);
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(Event(source.Calendar.Id, start, 60, "Quarterly review"), CancellationToken.None));
        var family = UiHarness.Run(() => harness.CalendarStore.SaveCalendarAsync(new CalendarInfo(default, null, "Family", CalendarSource.Local) { Color = 3 }, CancellationToken.None));
        UiHarness.Run(() => page.LoadAsync(CancellationToken.None));
        Assert.True(source.CanImport);
        Assert.True(source.CanExport);

        UiHarness.Run(() => page.ExportCommand.ExecuteAsync(source));
        Assert.EndsWith(".ics", harness.Files.SavedName, StringComparison.Ordinal);
        var text = System.Text.Encoding.UTF8.GetString(harness.Files.Saved!.ToArray());
        Assert.Contains("SUMMARY:Quarterly review", text, StringComparison.Ordinal);
        Assert.Equal("Calendar exported.", shell.StatusMessage);

        var target = page.Calendars.Single(c => c.Calendar.Id == family.Id);
        harness.Files.ToPick.Add(new Services.PickedFile("work.ics", "text/calendar", System.Text.Encoding.UTF8.GetBytes(text)));
        UiHarness.Run(() => page.ImportCommand.ExecuteAsync(target));
        UiHarness.Pump();
        var imported = UiHarness.Run(() => harness.CalendarStore.ListEventsAsync([family.Id], start.AddDays(-1), start.AddDays(1), CancellationToken.None));
        Assert.Equal(["Quarterly review"], imported.Select(e => e.Title));
        Assert.Equal(2, page.Days.SelectMany(d => d.Events).Count(b => b.Title == "Quarterly review"));

        // A file that is not a calendar is said, and nothing changes.
        harness.Files.ToPick.Clear();
        harness.Files.ToPick.Add(new Services.PickedFile("notes.ics", "text/calendar", System.Text.Encoding.UTF8.GetBytes("hello")));
        UiHarness.Run(() => page.ImportCommand.ExecuteAsync(target));
        Assert.Equal("notes.ics is not a calendar file (.ics), or it is too large.", shell.StatusMessage);
        window.Close();
    }
}

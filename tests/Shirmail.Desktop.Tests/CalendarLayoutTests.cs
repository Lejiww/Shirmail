// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Calendar;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests;

/// <summary>Placement of the calendar views and the repetitions offered by the editor.</summary>
public sealed class CalendarLayoutTests
{
    [Fact]
    public void Overlapping_events_share_the_width_and_others_take_all_of_it()
    {
        var layout = CalendarLayout.Arrange([(540, 600), (570, 630), (600, 660), (700, 760), (720, 730)]);

        // 9:00–10:00, 9:30–10:30 and 10:00–11:00 form one group of two columns (the third reuses the first).
        Assert.Equal([(0, 2), (1, 2), (0, 2), (0, 2), (1, 2)], layout);
        Assert.Equal([(0, 1)], CalendarLayout.Arrange([(0, 30)]));
        Assert.Empty(CalendarLayout.Arrange([]));
    }

    [Fact]
    public void Very_short_events_still_count_as_overlapping_their_visible_height()
    {
        // 9:00–9:05 is drawn 22 minutes high: 9:10 goes beside it, not under it.
        Assert.Equal([(0, 2), (1, 2)], CalendarLayout.Arrange([(540, 545), (550, 600)]));
    }

    [Theory]
    [InlineData(CalendarPeriod.Day, "2026-11-04", "2026-11-04", 1)]
    [InlineData(CalendarPeriod.WorkWeek, "2026-11-08", "2026-11-02", 5)]
    [InlineData(CalendarPeriod.Week, "2026-11-04", "2026-11-02", 7)]
    [InlineData(CalendarPeriod.Month, "2026-11-20", "2026-10-26", 42)]
    public void Each_view_shows_its_period(CalendarPeriod mode, string anchor, string first, int days) =>
        Assert.Equal((DateOnly.Parse(first, System.Globalization.CultureInfo.InvariantCulture), days),
            CalendarLayout.Range(mode, DateOnly.Parse(anchor, System.Globalization.CultureInfo.InvariantCulture), DayOfWeek.Monday));

    [Fact]
    public void Times_skipped_or_repeated_by_daylight_saving_are_handled()
    {
        var paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
        // 29 March 2026, 2:30 does not exist in Paris: 3:30 summer time.
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 3, 30, 0, TimeSpan.FromHours(2)), CalendarLayout.At(new DateOnly(2026, 3, 29), 150, paris));
        // 25 October 2026, 2:30 happens twice: the first one.
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(2)), CalendarLayout.At(new DateOnly(2026, 10, 25), 150, paris));
        Assert.Equal(15, CalendarLayout.Snap(8));
        Assert.Equal(0, CalendarLayout.Snap(7));
    }

    [Theory]
    [InlineData(null, RepeatKind.None)]
    [InlineData("FREQ=DAILY", RepeatKind.Daily)]
    [InlineData("FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR", RepeatKind.Weekdays)]
    [InlineData("FREQ=WEEKLY;BYDAY=WE", RepeatKind.Weekly)]
    [InlineData("FREQ=WEEKLY", RepeatKind.Weekly)]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=4", RepeatKind.Monthly)]
    [InlineData("FREQ=YEARLY;INTERVAL=1", RepeatKind.Yearly)]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=WE", RepeatKind.Custom)]
    [InlineData("FREQ=MONTHLY;BYDAY=-1FR", RepeatKind.Custom)]
    public void Rules_are_read_as_the_editor_offers_them(string? rule, RepeatKind kind) =>
        Assert.Equal(kind, SimpleRecurrence.Parse(rule, new DateTimeOffset(2026, 11, 4, 9, 0, 0, TimeSpan.FromHours(1))).Kind); // a Wednesday, the 4th

    [Fact]
    public void Rules_are_written_with_their_end()
    {
        var wednesday = new DateTimeOffset(2026, 11, 4, 9, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal("FREQ=WEEKLY;BYDAY=WE", new SimpleRecurrence(RepeatKind.Weekly).ToRule(wednesday, allDay: false));
        Assert.Equal("FREQ=DAILY;COUNT=5", new SimpleRecurrence(RepeatKind.Daily, RepeatEnd.AfterCount, Count: 5).ToRule(wednesday, allDay: false));
        Assert.Equal("FREQ=MONTHLY;BYMONTHDAY=4;UNTIL=20261231T225959Z",
            new SimpleRecurrence(RepeatKind.Monthly, RepeatEnd.OnDate, new DateOnly(2026, 12, 31)).ToRule(wednesday, allDay: false));
        Assert.Equal("FREQ=YEARLY;UNTIL=20301231", new SimpleRecurrence(RepeatKind.Yearly, RepeatEnd.OnDate, new DateOnly(2030, 12, 31)).ToRule(wednesday, allDay: true));
        Assert.Null(new SimpleRecurrence(RepeatKind.None).ToRule(wednesday, allDay: false));
        Assert.Equal("FREQ=HOURLY", new SimpleRecurrence(RepeatKind.Custom).ToRule(wednesday, false, "FREQ=HOURLY"));

        var read = SimpleRecurrence.Parse("FREQ=MONTHLY;BYMONTHDAY=4;UNTIL=20261231T225959Z", wednesday);
        Assert.Equal((RepeatKind.Monthly, RepeatEnd.OnDate, new DateOnly(2026, 12, 31)), (read.Kind, read.End, read.Until!.Value));
    }
}

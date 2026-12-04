// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Calendar;
using Shirmail.Domain.Calendar;

namespace Shirmail.Core.Tests.Application;

/// <summary>What the others are told after a meeting was created, changed or removed here.</summary>
public sealed class MeetingNotificationPlanTests
{
    private static readonly string[] Mine = ["me@example.org"];
    private static readonly Attendee Me = new("me@example.org", "Me");
    private static readonly Attendee Sam = new("sam@example.org", "Sam");
    private static readonly Attendee Bob = new("bob@example.org", "Bob");
    private static readonly Attendee Boss = new("boss@example.org", "Boss");

    private static CalendarEvent Event(params Attendee[] attendees) => new()
    {
        CalendarId = new CalendarId(1),
        Uid = "uid@example.org",
        Title = "Review",
        Start = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
        End = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
        Attendees = attendees,
    };

    [Fact]
    public void Nothing_is_told_about_an_event_of_the_user_alone_or_a_change_only_the_user_sees()
    {
        var alone = Event();
        Assert.Null(MeetingInvitations.PlanNotification(null, alone, organizer: true, Mine));

        var meeting = Event(Sam);
        Assert.Null(MeetingInvitations.PlanNotification(meeting, meeting with { Reminders = [TimeSpan.FromMinutes(5)] }, organizer: true, Mine));
    }

    [Fact]
    public void A_new_meeting_is_an_invitation_that_can_leave_at_once()
    {
        var plan = MeetingInvitations.PlanNotification(null, Event(Sam, Me, Bob), organizer: true, Mine);

        Assert.NotNull(plan);
        Assert.Equal(MeetingNotice.Invitation, plan.Notice);
        Assert.Equal(ItipMethod.Request, plan.Method);
        Assert.True(plan.CanSendDirectly);
        Assert.True(plan.ByOrganizer);
        Assert.Equal(["sam@example.org", "bob@example.org"], plan.Told.Select(a => a.Email));
        Assert.Empty(plan.Removed);
    }

    [Fact]
    public void A_change_by_the_organizer_is_an_update_written_first_and_removed_participants_are_cancelled()
    {
        var before = Event(Sam, Bob);
        var after = before with { Attendees = [Sam], Start = before.Start.AddHours(1), End = before.End.AddHours(1) };

        var plan = MeetingInvitations.PlanNotification(before, after, organizer: true, Mine);

        Assert.NotNull(plan);
        Assert.Equal(MeetingNotice.Update, plan.Notice);
        Assert.Equal(ItipMethod.Request, plan.Method);
        Assert.False(plan.CanSendDirectly);
        Assert.Same(after, plan.Event);
        Assert.Equal(["bob@example.org"], plan.Removed.Select(a => a.Email));
    }

    [Fact]
    public void Removing_a_meeting_or_all_its_participants_cancels_it_for_everyone_who_was_invited()
    {
        var before = Event(Sam, Bob);

        var deleted = MeetingInvitations.PlanNotification(before, null, organizer: true, Mine);
        var emptied = MeetingInvitations.PlanNotification(before, before with { Attendees = [] }, organizer: true, Mine);

        foreach (var plan in new[] { deleted, emptied })
        {
            Assert.NotNull(plan);
            Assert.Equal(MeetingNotice.Cancel, plan.Notice);
            Assert.Equal(ItipMethod.Cancel, plan.Method);
            Assert.Same(before, plan.Event);
            Assert.Equal(2, plan.Told.Count);
            Assert.Empty(plan.Removed);
        }
    }

    [Fact]
    public void A_participant_proposes_a_change_or_declines_to_the_organizer_and_the_others()
    {
        var invited = Event(Me, Sam) with { Organizer = Boss };
        var moved = invited with { Start = invited.Start.AddHours(1), End = invited.End.AddHours(1) };

        var counter = MeetingInvitations.PlanNotification(invited, moved, organizer: false, Mine);
        var decline = MeetingInvitations.PlanNotification(invited, null, organizer: false, Mine);

        Assert.NotNull(counter);
        Assert.Equal(MeetingNotice.Counter, counter.Notice);
        Assert.Equal(ItipMethod.Counter, counter.Method);
        Assert.Same(Boss, counter.Organizer);
        Assert.False(counter.ByOrganizer);
        Assert.Equal(["boss@example.org", "sam@example.org"], counter.Told.Select(a => a.Email));

        Assert.NotNull(decline);
        Assert.Equal(MeetingNotice.Decline, decline.Notice);
        Assert.Equal(ItipMethod.Reply, decline.Method);
        Assert.False(decline.CanSendDirectly);
    }

    [Fact]
    public void A_participant_of_a_meeting_without_organizer_has_nobody_to_write_to() =>
        Assert.Null(MeetingInvitations.PlanNotification(Event(Me, Sam), null, organizer: false, Mine));

    [Fact]
    public void The_organizer_is_never_told_twice_and_addresses_are_compared_without_case()
    {
        var item = Event(new Attendee("SAM@example.org", "Sam"), Sam, new Attendee("ME@example.org", "Me")) with { Organizer = Me };

        var plan = MeetingInvitations.PlanNotification(null, item, organizer: true, Mine);

        Assert.NotNull(plan);
        Assert.Single(plan.Told);
    }
}

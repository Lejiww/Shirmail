// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Compose;
using Shirmail.Domain.Calendar;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Calendar;

/// <summary>What the others are told about a change of a meeting made here.</summary>
public enum MeetingNotice
{
    /// <summary>The user organizes a new meeting: its invitation.</summary>
    Invitation,

    /// <summary>The user organizes the meeting and changed it: an updated invitation.</summary>
    Update,

    /// <summary>The user organizes the meeting and removed it (or its last participant): a cancellation.</summary>
    Cancel,

    /// <summary>The user was invited and removed the meeting: a refusal.</summary>
    Decline,

    /// <summary>The user was invited and changed the meeting: a proposal to the organizer.</summary>
    Counter,
}

/// <summary>
/// How the others hear about a change of a meeting: what is sent (<see cref="Method"/>), about which version of the
/// event, to whom (<see cref="Told"/>, the user aside), and the participants removed, who get a cancellation of their own.
/// </summary>
/// <param name="Notice">What kind of message it is.</param>
/// <param name="Method">The iTIP method of the calendar part.</param>
/// <param name="Event">The event the message speaks of (the one before the change when it was removed).</param>
/// <param name="Organizer">The organizer, when the user is only a participant; null when the user organizes it.</param>
/// <param name="Told">The people told: the participants, and the organizer when the user is not; never the user.</param>
/// <param name="Removed">The participants the organizer removed (cancellation sent to them alone).</param>
public sealed record NotificationPlan(
    MeetingNotice Notice,
    ItipMethod Method,
    CalendarEvent Event,
    Attendee? Organizer,
    IReadOnlyList<Attendee> Told,
    IReadOnlyList<Attendee> Removed)
{
    /// <summary>
    /// Only a new meeting's invitation can leave at once; any change is told in a message the user writes, as a
    /// reply to the mail that brought the event.
    /// </summary>
    public bool CanSendDirectly => Notice == MeetingNotice.Invitation;

    /// <summary>Whether the user organizes the meeting.</summary>
    public bool ByOrganizer => Organizer is null;
}

public sealed partial class MeetingInvitations
{
    /// <summary>
    /// What to tell the others after an event was created (<paramref name="before"/> null), changed, or removed
    /// (<paramref name="after"/> null) here; null when nobody is concerned: not a meeting, a change only the user
    /// sees (a reminder, the calendar), or an invitation without an organizer to write to.
    /// <list type="bullet">
    /// <item>The organizer sends the invitation, the update or the cancellation; participants removed get a cancellation.</item>
    /// <item>A participant writes to the organizer and the others: a removal declines, a change is proposed.</item>
    /// </list>
    /// </summary>
    /// <param name="organizer">Whether the user organizes the event (<see cref="IsOrganizerAsync"/>).</param>
    /// <param name="ownAddresses">The addresses of the user's accounts, never told.</param>
    public static NotificationPlan? PlanNotification(CalendarEvent? before, CalendarEvent? after, bool organizer, IReadOnlyCollection<string> ownAddresses)
    {
        ArgumentNullException.ThrowIfNull(ownAddresses);
        if (before?.IsMeeting != true && after?.IsMeeting != true)
        {
            return null;
        }

        if (before is not null && after is not null && !before.ChangedForParticipants(after))
        {
            return null; // a reminder or the calendar changed: it concerns the user alone
        }

        if (organizer)
        {
            var cancelled = after is null || !after.IsMeeting;
            var concerned = cancelled ? before! : after!;
            var notice = cancelled ? MeetingNotice.Cancel : before is null || !before.IsMeeting ? MeetingNotice.Invitation : MeetingNotice.Update;
            IReadOnlyList<Attendee> removed = cancelled || before is null ? [] : [.. before.Attendees.Where(a => !after!.Attendees.Any(b => b.Is(a.Email)))];
            return new NotificationPlan(notice, cancelled ? ItipMethod.Cancel : ItipMethod.Request, concerned, null, Others(concerned, null, ownAddresses), removed);
        }

        var item = after ?? before!;
        if (item.Organizer is not { } boss)
        {
            return null;
        }

        var gone = after is null;
        return new NotificationPlan(
            gone ? MeetingNotice.Decline : MeetingNotice.Counter,
            gone ? ItipMethod.Reply : ItipMethod.Counter,
            item,
            boss,
            Others(item, boss, ownAddresses),
            []);
    }

    /// <summary><see cref="PlanNotification"/>, the user's role and addresses read from the accounts.</summary>
    public async Task<NotificationPlan?> PlanNotificationAsync(CalendarEvent? before, CalendarEvent? after, CancellationToken cancellationToken)
    {
        var item = after ?? before;
        if (item is null)
        {
            return null;
        }

        var organizer = await IsOrganizerAsync(item, cancellationToken).ConfigureAwait(false);
        var own = (await _accounts.ListAsync(cancellationToken).ConfigureAwait(false)).Select(a => a.EmailAddress).ToList();
        return PlanNotification(before, after, organizer, own);
    }

    /// <summary>Sends the planned message at once, through the outbox; null when there was nobody to send it to or no account.</summary>
    public Task<SendRequestResult?> SendNotificationAsync(NotificationPlan plan, InvitationText text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return SendAsync(plan.Event, plan.Method, text, null, cancellationToken);
    }

    /// <summary>
    /// The planned message, to open in the message editor: a new meeting's invitation as a new message, any change
    /// as a reply to the mail that brought the event (<see cref="PrepareReplyToOriginalAsync"/>). Null without an account.
    /// </summary>
    public Task<Draft?> PrepareNotificationAsync(NotificationPlan plan, InvitationText text, Func<MessageSummary, QuoteTexts> quote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.CanSendDirectly
            ? PrepareAsync(plan.Event, plan.Method, text, null, withCalendar: true, cancellationToken)
            : PrepareReplyToOriginalAsync(plan.Event, plan.Method, text, quote, cancellationToken);
    }

    /// <summary>Sends the participants the organizer removed a cancellation of their own; null when nobody was removed.</summary>
    public Task<SendRequestResult?> CancelForRemovedAsync(NotificationPlan plan, InvitationText text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Removed.Count == 0
            ? Task.FromResult<SendRequestResult?>(null)
            : SendAsync(plan.Event, ItipMethod.Cancel, text, plan.Removed, cancellationToken);
    }

    /// <summary>
    /// The people told about an event: its participants (and its organizer when the user is not), the user aside.
    /// Without <paramref name="organizer"/> the event's organizer is left out too.
    /// </summary>
    private static List<Attendee> Others(CalendarEvent item, Attendee? organizer, IReadOnlyCollection<string> ownAddresses)
    {
        var people = organizer is null ? item.Attendees : [organizer, .. item.Attendees];
        return [.. people.Where(a => !ownAddresses.Any(a.Is) && (organizer is not null || item.Organizer is null || !a.Is(item.Organizer.Email)))
            .DistinctBy(a => a.Email, StringComparer.OrdinalIgnoreCase)];
    }
}

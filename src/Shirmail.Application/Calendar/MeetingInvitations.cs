// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Calendar;

/// <summary>Subject and text of an invitation message, written in the user's language by the presentation layer.</summary>
public sealed record InvitationText(string Subject, string Body);

/// <summary>
/// A calendar part received in a message, and where it stands: <see cref="Answer"/> how the user answered an
/// invitation already in the calendar, <see cref="ReplyRecorded"/> an answer received was applied to the meeting,
/// <see cref="CanRemove"/> the meeting cancelled is still in the calendar.
/// </summary>
public sealed record ReceivedInvitation(ItipMessage Message, ParticipationStatus? Answer, bool ReplyRecorded, bool CanRemove);

/// <summary>What an answer to an invitation did.</summary>
public sealed record AnswerResult(EventChange? Change, SendRequestResult? Reply);

/// <summary>
/// Meetings with any provider: invitations, updates and cancellations sent by e-mail in iTIP
/// (iMIP), through the outbox of the organizer's account, like any message; answers to invitations received;
/// and the answers and cancellations received applied to the calendar.
/// </summary>
public sealed partial class MeetingInvitations
{
    private readonly ICalendarStore _store;
    private readonly ICalendarCodec _codec;
    private readonly ManageEvents _events;
    private readonly SendMessage _send;
    private readonly IAccountRepository _accounts;
    private readonly TimeProvider _time;
    private readonly ILogger<MeetingInvitations> _logger;

    private readonly Mail.IMailStore? _mail;
    private readonly Composer? _composer;

    public MeetingInvitations(ICalendarStore store, ICalendarCodec codec, ManageEvents events, SendMessage send, IAccountRepository accounts, TimeProvider time, ILogger<MeetingInvitations> logger, Mail.IMailStore? mail = null, Composer? composer = null)
    {
        _mail = mail;
        _composer = composer;
        _store = store;
        _codec = codec;
        _events = events;
        _send = send;
        _accounts = accounts;
        _time = time;
        _logger = logger;
    }

    /// <summary>Reads the calendar part of a message (null: not an invitation Shirmail understands).</summary>
    public ItipMessage? Read(string? calendarText) => calendarText is null ? null : _codec.Read(calendarText, default);

    /// <summary>The account that sends the invitations of a calendar: its own account, else the first one.</summary>
    public async Task<Account?> OrganizerAccountAsync(CalendarId calendar, CancellationToken cancellationToken)
    {
        var info = (await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => c.Id == calendar);
        if (info?.AccountId is { } id && await _accounts.GetAsync(id, cancellationToken).ConfigureAwait(false) is { } own)
        {
            return own;
        }

        return (await _accounts.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <summary>
    /// Whether the user organizes this event: no organizer yet (an event of the user), or the organizer is one
    /// of the user's accounts. Only the organizer sends invitations, updates and cancellations.
    /// </summary>
    public async Task<bool> IsOrganizerAsync(CalendarEvent item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Organizer is null)
        {
            return true;
        }

        var accounts = await _accounts.ListAsync(cancellationToken).ConfigureAwait(false);
        return accounts.Any(a => item.Organizer.Is(a.EmailAddress));
    }

    /// <summary>
    /// The message that tells the others about a change of <paramref name="item"/> made here, ready to send or to
    /// open in the message editor (to write a few words); null when there is no one to tell or no account to write from.
    /// <list type="bullet">
    /// <item>The user organizes it: <see cref="ItipMethod.Request"/> (invitation, update) or <see cref="ItipMethod.Cancel"/>
    /// to its participants, or only to <paramref name="recipients"/> (participants removed get a cancellation).</item>
    /// <item>The user was invited: a change is proposed (<see cref="ItipMethod.Counter"/>), a removal declines
    /// (<see cref="ItipMethod.Reply"/>); the organizer and every other participant are told.</item>
    /// </list>
    /// Without <paramref name="withCalendar"/> the message is text only: the calendar's server sends the update itself (Microsoft).
    /// </summary>
    public async Task<Draft?> PrepareAsync(CalendarEvent item, ItipMethod method, InvitationText text, IReadOnlyCollection<Attendee>? recipients, bool withCalendar, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(text);
        if (await OrganizerAccountAsync(item.CalendarId, cancellationToken).ConfigureAwait(false) is not { } account)
        {
            return null;
        }

        if (method is ItipMethod.Counter or ItipMethod.Reply)
        {
            return Participant(item, method, text, account);
        }

        var organizer = item.Organizer ?? new Attendee(account.EmailAddress, account.DisplayName) { Status = ParticipationStatus.Accepted, Role = AttendeeRole.Chair };
        var to = (recipients ?? item.Attendees).Where(a => !a.Is(organizer.Email) && !a.Is(account.EmailAddress)).DistinctBy(a => a.Email, StringComparer.OrdinalIgnoreCase).ToList();
        if (to.Count == 0)
        {
            return null;
        }

        // A series goes with its changed dates; a date sent alone goes alone.
        IReadOnlyList<CalendarEvent> events = item.RecurrenceId is null && !item.Id.IsNew
            ? await _store.ListByUidAsync(item.CalendarId, item.Uid, cancellationToken).ConfigureAwait(false)
            : [item];
        if (events.Count == 0)
        {
            events = [item];
        }

        // A cancellation is a newer version than the meeting the participants hold.
        events = [.. events.Select(e => e with
        {
            Organizer = e.Organizer ?? organizer,
            Attendees = method == ItipMethod.Cancel && recipients is not null ? [.. recipients] : e.Attendees,
            Sequence = method == ItipMethod.Cancel ? e.Sequence + 1 : e.Sequence,
            Reminders = [],
        })];
        var draft = Draft(account, to, text);
        return withCalendar ? draft with { Calendar = new CalendarPart(Method(method), _codec.Write(method, events)) } : draft;
    }

    /// <summary>
    /// The message telling the participants about a change, written as a reply to the mail that brought the event
    /// (its invitation, received or sent, found on this computer by its UID): its subject and thread, the original
    /// quoted under the summary of the change; every participant (and the organizer) in To, the updated event
    /// attached. Without such a mail, the message of <see cref="PrepareAsync"/>.
    /// </summary>
    public async Task<Draft?> PrepareReplyToOriginalAsync(CalendarEvent item, ItipMethod method, InvitationText text, Func<MessageSummary, QuoteTexts> quote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(quote);
        if (await PrepareAsync(item, method, text, null, withCalendar: true, cancellationToken).ConfigureAwait(false) is not { } draft)
        {
            return null;
        }

        if (_mail is null || _composer is null
            || await _mail.FindByCalendarUidAsync(item.Uid, cancellationToken).ConfigureAwait(false) is not { } key
            || await _mail.GetMessageAsync(key, cancellationToken).ConfigureAwait(false) is not { } original
            || await _accounts.GetAsync(draft.AccountId, cancellationToken).ConfigureAwait(false) is not { } account)
        {
            return draft;
        }

        var content = await _mail.GetContentAsync(key, cancellationToken).ConfigureAwait(false);
        var reply = await _composer.CreateReplyAsync(account, original, content, replyAll: true, quote(original), cancellationToken).ConfigureAwait(false);
        var folder = await _mail.GetFolderAsync(original.FolderId, cancellationToken).ConfigureAwait(false);
        var summaryHtml = string.Concat(draft.Body.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n").Select(p => $"<p>{ComposeRules.TextToHtml(p)}</p>"));
        return draft with
        {
            Subject = reply.Subject,
            Body = draft.Body + reply.Body,
            HtmlBody = summaryHtml + reply.HtmlBody,
            InReplyTo = reply.InReplyTo,
            References = reply.References,
            // Marked as answered only in its own account.
            RepliedMessage = folder?.AccountId == draft.AccountId ? reply.RepliedMessage : null,
        };
    }

    /// <summary>
    /// The mail that brought an event (its invitation, received or sent, or a later update), found on this computer
    /// by the event's UID, with the account it belongs to; null when there is none.
    /// </summary>
    public async Task<(MessageSummary Message, AccountId Account)?> FindOriginalAsync(CalendarEvent item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_mail is null
            || await _mail.FindByCalendarUidAsync(item.Uid, cancellationToken).ConfigureAwait(false) is not { } key
            || await _mail.GetMessageAsync(key, cancellationToken).ConfigureAwait(false) is not { } message
            || await _mail.GetFolderAsync(message.FolderId, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return null;
        }

        return (message, folder.AccountId);
    }

    /// <summary>A participant's message: to the organizer and the other participants, the proposal or the refusal attached.</summary>
    private Draft? Participant(CalendarEvent item, ItipMethod method, InvitationText text, Account account)
    {
        if (item.Organizer is not { } organizer)
        {
            return null;
        }

        var me = item.Attendees.FirstOrDefault(a => a.Is(account.EmailAddress)) ?? new Attendee(account.EmailAddress, account.DisplayName);
        var others = item.Attendees.Where(a => !a.Is(account.EmailAddress) && !a.Is(organizer.Email));
        var to = new[] { organizer }.Concat(others).DistinctBy(a => a.Email, StringComparer.OrdinalIgnoreCase).ToList();
        var sent = item with
        {
            Attendees = method == ItipMethod.Reply ? [me with { Status = ParticipationStatus.Declined, ResponseRequested = false }] : item.Attendees,
            Reminders = [],
        };
        return Draft(account, to, text) with { Calendar = new CalendarPart(Method(method), _codec.Write(method, [sent])) };
    }

    /// <summary>Sends what <see cref="PrepareAsync"/> prepared, through the outbox; null when there was nothing to send.</summary>
    public async Task<SendRequestResult?> SendAsync(CalendarEvent item, ItipMethod method, InvitationText text, IReadOnlyCollection<Attendee>? recipients, CancellationToken cancellationToken, bool withCalendar = true)
    {
        if (await PrepareAsync(item, method, text, recipients, withCalendar, cancellationToken).ConfigureAwait(false) is not { } draft)
        {
            return null;
        }

        var result = await _send.ExecuteAsync(draft, cancellationToken).ConfigureAwait(false);
        LogSent(method, result.Accepted);
        return result;
    }

    /// <summary>
    /// Answers an invitation received by <paramref name="accountId"/>: Accepted or Tentative puts the meeting
    /// (with its changed dates) in the account's calendar or updates it there; Declined removes it. The answer
    /// goes to the organizer when <paramref name="sendReply"/> is set and the organizer asked for one.
    /// </summary>
    public async Task<AnswerResult> AnswerAsync(ItipMessage invitation, AccountId accountId, ParticipationStatus answer, InvitationText text, bool sendReply, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        ArgumentNullException.ThrowIfNull(text);
        var account = await _accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("The account of the invitation no longer exists.");
        var main = invitation.Main ?? throw new ArgumentException("The invitation has no event.", nameof(invitation));
        var calendar = await CalendarOfAsync(account, cancellationToken).ConfigureAwait(false);
        var me = main.Attendees.FirstOrDefault(a => a.Is(account.EmailAddress)) ?? new Attendee(account.EmailAddress, account.DisplayName);

        EventChange? change;
        if (answer == ParticipationStatus.Declined)
        {
            change = await RemoveAsync(calendar, invitation.Events, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var events = invitation.Events.Select(e => e with
            {
                CalendarId = calendar,
                Attendees = [.. e.Attendees.Select(a => a.Is(account.EmailAddress) ? a with { Status = answer } : a)],
                Status = answer == ParticipationStatus.Tentative ? EventStatus.Tentative : e.Status,
                Reminders = e.Reminders.Count > 0 ? e.Reminders : [TimeSpan.FromMinutes(15)],
            }).ToList();
            change = await PutAsync(calendar, events, cancellationToken).ConfigureAwait(false);
        }

        SendRequestResult? reply = null;
        if (sendReply && main.Organizer is { } organizer && !organizer.Is(account.EmailAddress))
        {
            var answered = invitation.Events.Select(e => e with { Attendees = [me with { Status = answer, ResponseRequested = false }] }).ToList();
            var draft = Draft(account, [organizer], text) with { Calendar = new CalendarPart(Method(ItipMethod.Reply), _codec.Write(ItipMethod.Reply, answered)) };
            reply = await _send.ExecuteAsync(draft, cancellationToken).ConfigureAwait(false);
        }

        LogAnswered(answer, reply is not null);
        return new AnswerResult(change, reply);
    }

    /// <summary>
    /// For a meeting the user was invited to and changed or removed in their own calendar: tells the organizer and
    /// the other participants. A removal declines; a change is proposed to the organizer (iTIP COUNTER), who decides.
    /// </summary>
    public Task<SendRequestResult?> TellOrganizerAsync(CalendarEvent item, bool removed, InvitationText text, CancellationToken cancellationToken) =>
        SendAsync(item, removed ? ItipMethod.Reply : ItipMethod.Counter, text, null, cancellationToken);

    /// <summary>
    /// Applies an answer received by the organizer, without knowing who sent the mail. Kept for existing
    /// callers: prefer the overload that takes the sender's address, which refuses an answer written
    /// on behalf of someone else.
    /// </summary>
    public Task<bool> ApplyReplyAsync(ItipMessage reply, AccountId accountId, CancellationToken cancellationToken) =>
        ApplyReplyAsync(reply, accountId, null, cancellationToken);

    /// <summary>
    /// Applies an answer received by the organizer: the participant's status in the meeting (in any calendar of
    /// the account's) becomes the one answered. An answer speaks for one participant only, who must be the
    /// sender of the mail (<paramref name="senderAddress"/>, when known), and an answer to an older version
    /// of the meeting (lower SEQUENCE) is ignored. False when nothing was changed.
    /// </summary>
    public async Task<bool> ApplyReplyAsync(ItipMessage reply, AccountId accountId, string? senderAddress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.Method != ItipMethod.Reply || reply.Main is not { } answer || answer.Attendees.Count != 1)
        {
            return false;
        }

        var participant = answer.Attendees[0];
        if (senderAddress is not null && !participant.Is(senderAddress.Trim()))
        {
            LogReplyRefused();
            return false;
        }

        var updated = false;
        foreach (var calendar in await CalendarsOfAsync(accountId, cancellationToken).ConfigureAwait(false))
        {
            var family = await _store.ListByUidAsync(calendar, answer.Uid, cancellationToken).ConfigureAwait(false);
            foreach (var item in family.Where(e => (answer.RecurrenceId is null || e.RecurrenceId == answer.RecurrenceId) && answer.Sequence >= e.Sequence))
            {
                var attendees = item.Attendees.Select(a => participant.Is(a.Email) ? a with { Status = participant.Status } : a).ToList();
                if (!attendees.SequenceEqual(item.Attendees))
                {
                    await _store.SaveEventAsync(item with { Attendees = attendees, UpdatedAt = _time.GetUtcNow() }, cancellationToken).ConfigureAwait(false);
                    updated = true;
                }
            }
        }

        if (updated)
        {
            _events.NotifyChanged();
        }

        return updated;
    }

    /// <summary>
    /// Applies a cancellation received, without knowing who sent the mail. Kept for existing callers:
    /// prefer the overload that takes the sender's address.
    /// </summary>
    public Task<EventChange?> ApplyCancelAsync(ItipMessage cancel, AccountId accountId, CancellationToken cancellationToken) =>
        ApplyCancelAsync(cancel, accountId, null, cancellationToken);

    /// <summary>
    /// Applies a cancellation received: the meeting (or the cancelled date) leaves the account's calendars. Only
    /// the organizer of the meeting in the calendar can cancel it: the cancellation must name that organizer, and
    /// so must the sender of the mail (<paramref name="senderAddress"/>, when known). A meeting the user organizes,
    /// or an older version than the one in the calendar (lower SEQUENCE), is left as it is (null).
    /// </summary>
    public async Task<EventChange?> ApplyCancelAsync(ItipMessage cancel, AccountId accountId, string? senderAddress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cancel);
        if (cancel.Method != ItipMethod.Cancel || cancel.Events.Count == 0)
        {
            return null;
        }

        var account = await _accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (account is null)
        {
            return null;
        }

        var calendar = await CalendarOfAsync(account, cancellationToken).ConfigureAwait(false);
        var family = await _store.ListByUidAsync(calendar, cancel.Events[0].Uid, cancellationToken).ConfigureAwait(false);
        if (family.Count > 0)
        {
            var stored = family.FirstOrDefault(e => e.RecurrenceId is null) ?? family[0];
            var organizer = stored.Organizer;
            var claimed = cancel.Events[0].Organizer;
            if (organizer is null || organizer.Is(account.EmailAddress)
                || claimed is null || !organizer.Is(claimed.Email)
                || (senderAddress is not null && !organizer.Is(senderAddress.Trim()))
                || cancel.Events.Max(e => e.Sequence) < stored.Sequence)
            {
                LogCancelRefused();
                return null;
            }
        }

        return await RemoveAsync(calendar, cancel.Events, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the calendar part of a message shown in <paramref name="accountId"/> and does what receiving it calls
    /// for: an answer is applied to the meeting (once is enough: applying it again changes nothing), only when it
    /// comes from the participant it speaks for (<paramref name="senderAddress"/>); a cancellation is never applied
    /// on its own, the user removes the meeting (<see cref="ApplyCancelAsync(ItipMessage, AccountId, string?, CancellationToken)"/>).
    /// Null when the message carries no calendar object Shirmail understands.
    /// </summary>
    public async Task<ReceivedInvitation?> ReceiveAsync(string? calendarText, AccountId accountId, string? senderAddress, CancellationToken cancellationToken)
    {
        if (Read(calendarText) is not { Main: not null } message)
        {
            return null;
        }

        switch (message.Method)
        {
            case ItipMethod.Reply:
                var recorded = await ApplyReplyAsync(message, accountId, senderAddress, cancellationToken).ConfigureAwait(false);
                return new ReceivedInvitation(message, null, recorded, false);
            case ItipMethod.Cancel:
                var present = await CurrentAnswerAsync(message, accountId, cancellationToken).ConfigureAwait(false) is not null;
                return new ReceivedInvitation(message, null, false, present);
            default:
                return new ReceivedInvitation(message, await CurrentAnswerAsync(message, accountId, cancellationToken).ConfigureAwait(false), false, false);
        }
    }

    /// <summary>Calendar parts looked at in one batch by <see cref="ApplyReceivedRepliesAsync"/>.</summary>
    public const int ReceivedBatch = 50;

    /// <summary>
    /// Applies the answers to meetings found in messages downloaded since the last call (by the synchronization or
    /// the download ahead), without the user opening them: each is applied as <see cref="ReceiveAsync"/> would,
    /// only when it comes from the participant it speaks for. Invitations and cancellations wait for the user.
    /// Each calendar part is looked at once, even when unreadable. Returns how many answers changed a meeting.
    /// </summary>
    public async Task<int> ApplyReceivedRepliesAsync(CancellationToken cancellationToken)
    {
        if (_mail is null)
        {
            return 0;
        }

        var applied = 0;
        while (true)
        {
            var parts = await _mail.GetUnhandledCalendarPartsAsync(ReceivedBatch, cancellationToken).ConfigureAwait(false);
            if (parts.Count == 0)
            {
                break;
            }

            foreach (var part in parts)
            {
                if (Read(part.Calendar) is { Method: ItipMethod.Reply } reply
                    && await ApplyReplyAsync(reply, part.AccountId, part.SenderAddress ?? string.Empty, cancellationToken).ConfigureAwait(false))
                {
                    applied++;
                }
            }

            await _mail.MarkCalendarPartsHandledAsync([.. parts.Select(p => p.Key)], cancellationToken).ConfigureAwait(false);
            if (parts.Count < ReceivedBatch)
            {
                break;
            }
        }

        if (applied > 0)
        {
            LogRepliesApplied(applied);
        }

        return applied;
    }

    /// <summary>Whether the meeting of an invitation is already in a calendar of the account, and how the user answered.</summary>
    public async Task<ParticipationStatus?> CurrentAnswerAsync(ItipMessage invitation, AccountId accountId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        var account = await _accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (account is null || invitation.Main is not { } main)
        {
            return null;
        }

        foreach (var calendar in await CalendarsOfAsync(accountId, cancellationToken).ConfigureAwait(false))
        {
            var family = await _store.ListByUidAsync(calendar, main.Uid, cancellationToken).ConfigureAwait(false);
            if (family.FirstOrDefault() is { } stored)
            {
                return stored.Attendees.FirstOrDefault(a => a.Is(account.EmailAddress))?.Status ?? ParticipationStatus.Accepted;
            }
        }

        return null;
    }

    private async Task<EventChange?> PutAsync(CalendarId calendar, List<CalendarEvent> events, CancellationToken cancellationToken)
    {
        var existing = events.Count == 0 ? [] : await _store.ListByUidAsync(calendar, events[0].Uid, cancellationToken).ConfigureAwait(false);
        var before = new List<CalendarEvent>();
        var created = new List<CalendarEventId>();
        foreach (var item in events)
        {
            var current = existing.FirstOrDefault(e => e.RecurrenceId == item.RecurrenceId);
            if (current is not null && current.Sequence > item.Sequence)
            {
                continue; // an older version of the meeting than the one in the calendar
            }

            var saved = await _store.SaveEventAsync(
                item with { Id = current?.Id ?? default, Reminders = current?.Reminders ?? item.Reminders, UpdatedAt = _time.GetUtcNow() },
                cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                created.Add(saved.Id);
            }
            else
            {
                before.Add(current);
            }
        }

        _events.NotifyChanged();
        return new EventChange(before, created);
    }

    private async Task<EventChange?> RemoveAsync(CalendarId calendar, IReadOnlyList<CalendarEvent> events, CancellationToken cancellationToken)
    {
        if (events.Count == 0)
        {
            return null;
        }

        var family = await _store.ListByUidAsync(calendar, events[0].Uid, cancellationToken).ConfigureAwait(false);
        if (family.Count == 0)
        {
            return new EventChange([], []);
        }

        var series = family.FirstOrDefault(e => e.RecurrenceId is null);
        var dates = events.Where(e => e.RecurrenceId is not null).Select(e => e.RecurrenceId!.Value).ToList();
        if (dates.Count > 0 && events.All(e => e.RecurrenceId is not null) && series is { IsRecurring: true })
        {
            // Some dates of a series: they leave the series.
            var before = new List<CalendarEvent> { series };
            foreach (var copy in family.Where(e => e.RecurrenceId is { } r && dates.Contains(r)))
            {
                before.Add(copy);
                await _store.DeleteEventAsync(copy.Id, cancellationToken).ConfigureAwait(false);
            }

            await _store.SaveEventAsync(series with { ExceptionDates = [.. series.ExceptionDates, .. dates], UpdatedAt = _time.GetUtcNow() }, cancellationToken).ConfigureAwait(false);
            _events.NotifyChanged();
            return new EventChange(before, []);
        }

        foreach (var item in family)
        {
            await _store.DeleteEventAsync(item.Id, cancellationToken).ConfigureAwait(false);
        }

        _events.NotifyChanged();
        return new EventChange(family, []);
    }

    /// <summary>The calendar where the invitations of an account go: its first writable one (created if missing).</summary>
    private async Task<CalendarId> CalendarOfAsync(Account account, CancellationToken cancellationToken)
    {
        var calendars = await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false);
        if (calendars.FirstOrDefault(c => c.AccountId == account.Id && !c.IsReadOnly) is { } own)
        {
            return own.Id;
        }

        return (await _store.SaveCalendarAsync(new CalendarInfo(default, account.Id, account.EmailAddress, CalendarSource.Local) { Color = account.ColorIndex ?? CalendarInfo.ColorSlot(calendars.Count) }, cancellationToken).ConfigureAwait(false)).Id;
    }

    private async Task<IReadOnlyList<CalendarId>> CalendarsOfAsync(AccountId accountId, CancellationToken cancellationToken) =>
        [.. (await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false)).Where(c => c.AccountId == accountId || c.AccountId is null).Select(c => c.Id)];

    private Draft Draft(Account account, IReadOnlyList<Attendee> to, InvitationText text) => new(
        default,
        account.Id,
        ComposeRules.FormatRecipients([.. to.Select(a => new MailboxAddress(string.IsNullOrWhiteSpace(a.Name) ? null : a.Name, a.Email))]),
        string.Empty,
        string.Empty,
        text.Subject,
        text.Body,
        [],
        ComposeRules.NewMessageId(account.EmailAddress),
        null,
        [],
        null,
        _time.GetUtcNow());

    private static string Method(ItipMethod method) => method.ToString().ToUpperInvariant();

    [LoggerMessage(Level = LogLevel.Information, Message = "Meeting {Method} queued (accepted: {Accepted})")]
    private partial void LogSent(ItipMethod method, bool accepted);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Meeting answer ignored: it does not come from the participant it speaks for")]
    private partial void LogReplyRefused();

    [LoggerMessage(Level = LogLevel.Information, Message = "Meeting answers received applied to the calendar: {Count}")]
    private partial void LogRepliesApplied(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Meeting cancellation ignored: it does not come from the organizer, or it is older than the meeting")]
    private partial void LogCancelRefused();

    [LoggerMessage(Level = LogLevel.Information, Message = "Invitation answered: {Answer} (reply sent: {Replied})")]
    private partial void LogAnswered(ParticipationStatus answer, bool replied);
}

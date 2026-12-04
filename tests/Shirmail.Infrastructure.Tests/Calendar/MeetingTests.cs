// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Shirmail.Application.Calendar;
using Shirmail.Application.Compose;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;
using Shirmail.Infrastructure.Calendar;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Storage;
using Shirmail.Infrastructure.Tests.Storage;

namespace Shirmail.Infrastructure.Tests.Calendar;

/// <summary>Meetings by e-mail (iTIP over iMIP), with any provider: the real MIME is built, sent and read back.</summary>
public sealed class MeetingTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 11, 5, 13, 0, 0, TimeSpan.Zero);
    private static readonly InvitationText Text = new("Invitation: Quote review", "You are invited.");

    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private readonly ScriptedSmtp _smtp = new();
    private readonly IcalCalendarCodec _codec = new();
    private readonly IcalRecurrenceExpander _recurrence = new();
    private Account _account = null!;
    private SqliteCalendarStore _store = null!;
    private ManageEvents _events = null!;
    private MeetingInvitations _meetings = null!;
    private CalendarId _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount(); // ada@example.org
        await _db.Accounts.AddAsync(_account, Ct);
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        var operations = new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        var outbox = new SqliteOutboxStore(_db.Database);
        var processor = new OutboxProcessor(outbox, _db.Accounts, TestCredentials.For(new StaticVault("pw")), _smtp, _db.Mail, _db.Operations, operations, NullLogger<OutboxProcessor>.Instance);
        await new SynchronizeAccount(access, _db.Mail, operations, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
        var send = new SendMessage(new SqliteDraftStore(_db.Database), outbox, _db.Accounts, new MimeKitComposer(), processor, TimeProvider.System, NullLogger<SendMessage>.Instance);
        _store = new SqliteCalendarStore(_db.Database);
        _events = new ManageEvents(_store, _recurrence, TimeProvider.System, NullLogger<ManageEvents>.Instance);
        _meetings = new MeetingInvitations(_store, _codec, _events, send, _db.Accounts, TimeProvider.System, NullLogger<MeetingInvitations>.Instance);
        _calendar = (await new CalendarSetup(_store, NullLogger<CalendarSetup>.Instance).EnsureAsync([_account], Ct)).Single().Id;
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private CalendarEvent Meeting(params Attendee[] attendees) => new()
    {
        CalendarId = _calendar,
        Uid = CalendarEvent.NewUid(),
        Title = "Quote review",
        Location = "Room 2",
        Start = Start,
        End = Start.AddHours(1),
        TimeZone = "UTC",
        Attendees = attendees,
    };

    private (IReadOnlyList<string> Recipients, MimeMessage Mime, ItipMessage Calendar) LastSent()
    {
        var (_, recipients, bytes) = _smtp.Sent[^1];
        var mime = MimeMessage.Load(new MemoryStream(bytes));
        var text = MailKitImapSession.CalendarOf(mime)!;
        return (recipients, mime, _codec.Read(text, default)!);
    }

    [Fact]
    public async Task The_organizer_sends_an_invitation_every_client_understands()
    {
        var saved = (await _events.SaveAsync(Meeting(new Attendee("sam@example.org", "Sam"), new Attendee("bob@example.org", "Bob")), Ct)).Result.Event!;

        var result = await _meetings.SendAsync(saved, ItipMethod.Request, Text, null, Ct);

        Assert.True(result!.Accepted);
        var (recipients, mime, calendar) = LastSent();
        Assert.Equal(["sam@example.org", "bob@example.org"], recipients);
        Assert.Equal("Invitation: Quote review", mime.Subject);
        var part = mime.BodyParts.OfType<TextPart>().Single(p => p.ContentType.IsMimeType("text", "calendar"));
        Assert.Equal("REQUEST", part.ContentType.Parameters["method"]);
        Assert.Contains(mime.Attachments.OfType<MimePart>(), a => a.FileName == "invite.ics");
        Assert.Equal(ItipMethod.Request, calendar.Method);
        Assert.Equal(("ada@example.org", saved.Uid), (calendar.Main!.Organizer!.Email, calendar.Main.Uid));
        Assert.All(calendar.Main.Attendees, a => Assert.True(a.ResponseRequested));

        // The organizer alone: nobody to invite.
        Assert.Null(await _meetings.SendAsync(saved with { Attendees = [new Attendee("ada@example.org", "Ada")] }, ItipMethod.Request, Text, null, Ct));
    }

    [Fact]
    public async Task An_invitation_received_is_accepted_into_the_calendar_and_answered()
    {
        var invitation = new ItipMessage(ItipMethod.Request, [Meeting(new Attendee("ada@example.org", "Ada"), new Attendee("sam@example.org", "Sam") { Status = ParticipationStatus.Accepted })
            with { CalendarId = default, Organizer = new Attendee("sam@example.org", "Sam"), Sequence = 2 }]);
        Assert.Null(await _meetings.CurrentAnswerAsync(invitation, _account.Id, Ct));

        var answer = await _meetings.AnswerAsync(invitation, _account.Id, ParticipationStatus.Accepted, new InvitationText("Accepted: Quote review", "Ada accepted."), sendReply: true, Ct);

        var stored = Assert.Single(await _store.ListByUidAsync(_calendar, invitation.Main!.Uid, Ct));
        Assert.Equal(ParticipationStatus.Accepted, stored.Attendees.Single(a => a.Is("ada@example.org")).Status);
        Assert.Equal([TimeSpan.FromMinutes(15)], stored.Reminders);
        Assert.Equal(ParticipationStatus.Accepted, await _meetings.CurrentAnswerAsync(invitation, _account.Id, Ct));
        Assert.True(answer.Reply!.Accepted);
        var (recipients, _, reply) = LastSent();
        Assert.Equal(["sam@example.org"], recipients);
        Assert.Equal(ItipMethod.Reply, reply.Method);
        var me = Assert.Single(reply.Main!.Attendees);
        Assert.Equal(("ada@example.org", ParticipationStatus.Accepted), (me.Email, me.Status));

        // Declined later: the meeting leaves the calendar, the organizer is told.
        await _meetings.AnswerAsync(invitation, _account.Id, ParticipationStatus.Declined, new InvitationText("Declined: Quote review", "Ada declined."), sendReply: true, Ct);
        Assert.Empty(await _store.ListByUidAsync(_calendar, invitation.Main.Uid, Ct));
        Assert.Equal(ParticipationStatus.Declined, LastSent().Calendar.Main!.Attendees.Single().Status);

        // An older version of the meeting never replaces a newer one.
        await _meetings.AnswerAsync(invitation, _account.Id, ParticipationStatus.Tentative, Text, sendReply: false, Ct);
        await _meetings.AnswerAsync(new ItipMessage(ItipMethod.Request, [invitation.Main with { Title = "Old title", Sequence = 1 }]), _account.Id, ParticipationStatus.Accepted, Text, sendReply: false, Ct);
        var kept = Assert.Single(await _store.ListByUidAsync(_calendar, invitation.Main.Uid, Ct));
        Assert.Equal(("Quote review", EventStatus.Tentative), (kept.Title, kept.Status));
    }

    [Fact]
    public async Task Answers_received_update_the_participants_of_the_meeting()
    {
        var saved = (await _events.SaveAsync(Meeting(new Attendee("sam@example.org", "Sam"), new Attendee("bob@example.org", "Bob")) with { Organizer = new Attendee("ada@example.org", "Ada") }, Ct)).Result.Event!;
        var reply = new ItipMessage(ItipMethod.Reply, [saved with { Attendees = [new Attendee("sam@example.org", "Sam") { Status = ParticipationStatus.Tentative }] }]);

        Assert.True(await _meetings.ApplyReplyAsync(reply, _account.Id, Ct));

        var stored = (await _store.GetEventAsync(saved.Id, Ct))!;
        Assert.Equal(ParticipationStatus.Tentative, stored.Attendees.Single(a => a.Is("sam@example.org")).Status);
        Assert.Equal(ParticipationStatus.NeedsAction, stored.Attendees.Single(a => a.Is("bob@example.org")).Status);
        Assert.False(await _meetings.ApplyReplyAsync(reply, _account.Id, Ct)); // already applied
        Assert.True(await _meetings.IsOrganizerAsync(stored, Ct));
    }

    [Fact]
    public async Task An_answer_counts_only_from_its_participant_for_one_participant_and_a_current_version()
    {
        var saved = (await _events.SaveAsync(Meeting(new Attendee("sam@example.org", "Sam"), new Attendee("bob@example.org", "Bob")) with { Organizer = new Attendee("ada@example.org", "Ada"), Sequence = 2 }, Ct)).Result.Event!;
        ItipMessage Reply(int sequence, params Attendee[] attendees) => new(ItipMethod.Reply, [saved with { Sequence = sequence, Attendees = attendees }]);
        var samDeclines = new Attendee("sam@example.org", "Sam") { Status = ParticipationStatus.Declined };
        var bobDeclines = new Attendee("bob@example.org", "Bob") { Status = ParticipationStatus.Declined };

        Assert.False(await _meetings.ApplyReplyAsync(Reply(2, samDeclines), _account.Id, "mallory@evil.example", Ct)); // written by someone else
        Assert.False(await _meetings.ApplyReplyAsync(Reply(2, samDeclines, bobDeclines), _account.Id, "sam@example.org", Ct)); // speaks for two
        Assert.False(await _meetings.ApplyReplyAsync(Reply(1, samDeclines), _account.Id, "sam@example.org", Ct)); // older version
        Assert.All((await _store.GetEventAsync(saved.Id, Ct))!.Attendees, a => Assert.Equal(ParticipationStatus.NeedsAction, a.Status));

        Assert.True(await _meetings.ApplyReplyAsync(Reply(2, samDeclines), _account.Id, "SAM@example.org", Ct));
        Assert.Equal(ParticipationStatus.Declined, (await _store.GetEventAsync(saved.Id, Ct))!.Attendees.Single(a => a.Is("sam@example.org")).Status);
    }

    [Fact]
    public async Task Receiving_an_answer_applies_it_and_receiving_a_cancellation_only_says_the_meeting_can_go()
    {
        var saved = (await _events.SaveAsync(Meeting(new Attendee("sam@example.org", "Sam")) with { Organizer = new Attendee("ada@example.org", "Ada") }, Ct)).Result.Event!;
        var reply = _codec.Write(ItipMethod.Reply, [saved with { Attendees = [new Attendee("sam@example.org", "Sam") { Status = ParticipationStatus.Accepted }] }]);

        Assert.False((await _meetings.ReceiveAsync(reply, _account.Id, "mallory@evil.example", Ct))!.ReplyRecorded);
        var received = await _meetings.ReceiveAsync(reply, _account.Id, "sam@example.org", Ct);
        Assert.True(received!.ReplyRecorded);
        Assert.Equal(ParticipationStatus.Accepted, (await _store.GetEventAsync(saved.Id, Ct))!.Attendees.Single().Status);
        Assert.False((await _meetings.ReceiveAsync(reply, _account.Id, "sam@example.org", Ct))!.ReplyRecorded); // once is enough

        var invitation = Meeting(new Attendee("ada@example.org", "Ada")) with { Organizer = new Attendee("sam@example.org", "Sam") };
        await _meetings.AnswerAsync(new ItipMessage(ItipMethod.Request, [invitation]), _account.Id, ParticipationStatus.Tentative, Text, sendReply: false, Ct);
        Assert.Equal(ParticipationStatus.Tentative, (await _meetings.ReceiveAsync(_codec.Write(ItipMethod.Request, [invitation]), _account.Id, "sam@example.org", Ct))!.Answer);

        var cancel = await _meetings.ReceiveAsync(_codec.Write(ItipMethod.Cancel, [invitation with { Sequence = 1 }]), _account.Id, "sam@example.org", Ct);
        Assert.True(cancel!.CanRemove);
        Assert.Single(await _store.ListByUidAsync(_calendar, invitation.Uid, Ct)); // removed by the user only

        Assert.Null(await _meetings.ReceiveAsync("not a calendar", _account.Id, null, Ct));
    }

    [Fact]
    public async Task Answers_downloaded_are_applied_once_without_opening_them_and_only_from_their_participant()
    {
        var saved = (await _events.SaveAsync(Meeting(new Attendee("sam@example.org", "Sam"), new Attendee("bob@example.org", "Bob")) with { Organizer = new Attendee("ada@example.org", "Ada") }, Ct)).Result.Event!;
        string Answer(string who, ParticipationStatus status) => _codec.Write(ItipMethod.Reply, [saved with { Attendees = [new Attendee(who, who) { Status = status }] }]);

        var inbox = _server["INBOX"];
        inbox.Add("Accepted: Quote review", from: "sam@example.org");
        inbox.Add("Declined: Quote review", from: "mallory@evil.example");
        inbox.Add("Invitation: Lunch", from: "sam@example.org");
        inbox.Add("Broken", from: "bob@example.org");
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        await new SynchronizeAccount(access, _db.Mail, new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance), NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
        var folder = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == Domain.Mail.SpecialFolder.Inbox);
        var messages = (await _db.Mail.GetMessagesAsync(folder.Id, 0, 10, unreadOnly: false, Ct)).ToDictionary(m => m.Subject, m => m.Key);
        async Task Downloaded(string subject, string calendar) =>
            await _db.Mail.SaveContentAsync(new Domain.Mail.MessageContent(messages[subject], "text", false, [], []) { Calendar = calendar }, Ct);
        await Downloaded("Accepted: Quote review", Answer("sam@example.org", ParticipationStatus.Accepted));
        await Downloaded("Declined: Quote review", Answer("bob@example.org", ParticipationStatus.Declined)); // written for someone else
        await Downloaded("Invitation: Lunch", _codec.Write(ItipMethod.Request, [Meeting(new Attendee("ada@example.org", "Ada")) with { Organizer = new Attendee("sam@example.org", "Sam") }]));
        await Downloaded("Broken", "not a calendar");

        var meetings = new MeetingInvitations(_store, _codec, _events, null!, _db.Accounts, TimeProvider.System, NullLogger<MeetingInvitations>.Instance, _db.Mail);
        Assert.Equal(1, await meetings.ApplyReceivedRepliesAsync(Ct));

        var stored = (await _store.GetEventAsync(saved.Id, Ct))!;
        Assert.Equal(ParticipationStatus.Accepted, stored.Attendees.Single(a => a.Is("sam@example.org")).Status);
        Assert.Equal(ParticipationStatus.NeedsAction, stored.Attendees.Single(a => a.Is("bob@example.org")).Status);
        Assert.Empty(await _db.Mail.GetUnhandledCalendarPartsAsync(10, Ct)); // each looked at once, the invitation waits for the user
        Assert.Equal(0, await meetings.ApplyReceivedRepliesAsync(Ct));
        Assert.Single(await _store.ListByUidAsync(_calendar, saved.Uid, Ct));

        // Downloaded again with another calendar part: looked at again.
        await Downloaded("Broken", Answer("bob@example.org", ParticipationStatus.Tentative));
        Assert.Equal(1, await meetings.ApplyReceivedRepliesAsync(Ct));
        Assert.Equal(ParticipationStatus.Tentative, (await _store.GetEventAsync(saved.Id, Ct))!.Attendees.Single(a => a.Is("bob@example.org")).Status);
    }

    [Fact]
    public async Task A_planned_update_tells_the_participants_and_cancels_for_those_removed()
    {
        var before = (await _events.SaveAsync(Meeting(new Attendee("sam@example.org", "Sam"), new Attendee("bob@example.org", "Bob")), Ct)).Result.Event!;
        var after = before with { Attendees = [new Attendee("sam@example.org", "Sam")], Location = "Room 3" };

        var plan = await _meetings.PlanNotificationAsync(before, after, Ct);

        Assert.Equal(MeetingNotice.Update, plan!.Notice);
        Assert.Equal(["sam@example.org"], plan.Told.Select(a => a.Email));
        Assert.True((await _meetings.SendNotificationAsync(plan, Text, Ct))!.Accepted);
        Assert.Equal(["sam@example.org"], LastSent().Recipients);
        Assert.True((await _meetings.CancelForRemovedAsync(plan, Text, Ct))!.Accepted);
        var (recipients, _, calendar) = LastSent();
        Assert.Equal(["bob@example.org"], recipients);
        Assert.Equal(ItipMethod.Cancel, calendar.Method);

        var draft = await _meetings.PrepareNotificationAsync(plan, Text, _ => throw new InvalidOperationException("No original mail here."), Ct);
        Assert.Equal("REQUEST", draft!.Calendar!.Method);
    }

    [Fact]
    public async Task Only_the_organizer_can_cancel_a_meeting()
    {
        var invitation = Meeting(new Attendee("ada@example.org", "Ada")) with { Organizer = new Attendee("sam@example.org", "Sam"), Sequence = 3 };
        await _meetings.AnswerAsync(new ItipMessage(ItipMethod.Request, [invitation]), _account.Id, ParticipationStatus.Accepted, Text, sendReply: false, Ct);

        Assert.Null(await _meetings.ApplyCancelAsync(new ItipMessage(ItipMethod.Cancel, [invitation with { Organizer = new Attendee("mallory@evil.example", "Mallory") }]), _account.Id, "mallory@evil.example", Ct));
        Assert.Null(await _meetings.ApplyCancelAsync(new ItipMessage(ItipMethod.Cancel, [invitation]), _account.Id, "mallory@evil.example", Ct)); // names the organizer, sent by another
        Assert.Null(await _meetings.ApplyCancelAsync(new ItipMessage(ItipMethod.Cancel, [invitation with { Sequence = 1 }]), _account.Id, "sam@example.org", Ct)); // older
        Assert.Single(await _store.ListByUidAsync(_calendar, invitation.Uid, Ct));

        // A meeting the user organizes is never cancelled from outside.
        var own = (await _events.SaveAsync(Meeting(new Attendee("sam@example.org", "Sam")) with { Organizer = new Attendee("ada@example.org", "Ada") }, Ct)).Result.Event!;
        Assert.Null(await _meetings.ApplyCancelAsync(new ItipMessage(ItipMethod.Cancel, [own]), _account.Id, "ada@example.org", Ct));
        Assert.Single(await _store.ListByUidAsync(_calendar, own.Uid, Ct));

        Assert.NotNull(await _meetings.ApplyCancelAsync(new ItipMessage(ItipMethod.Cancel, [invitation with { Sequence = 4 }]), _account.Id, "sam@example.org", Ct));
        Assert.Empty(await _store.ListByUidAsync(_calendar, invitation.Uid, Ct));
    }

    [Fact]
    public async Task Cancellations_received_remove_the_meeting_or_one_of_its_dates()
    {
        var invitation = Meeting(new Attendee("ada@example.org", "Ada")) with { Organizer = new Attendee("sam@example.org", "Sam"), RecurrenceRule = "FREQ=DAILY;COUNT=3" };
        await _meetings.AnswerAsync(new ItipMessage(ItipMethod.Request, [invitation]), _account.Id, ParticipationStatus.Accepted, Text, sendReply: false, Ct);
        Assert.False(await _meetings.IsOrganizerAsync(invitation, Ct));

        // The second date only.
        await _meetings.ApplyCancelAsync(new ItipMessage(ItipMethod.Cancel, [invitation with { RecurrenceRule = null, RecurrenceId = Start.AddDays(1), Start = Start.AddDays(1), End = Start.AddDays(1).AddHours(1) }]), _account.Id, Ct);
        var occurrences = await new CalendarQueries(_store, _recurrence).OccurrencesAsync(Start.AddDays(-1), Start.AddDays(5), Ct);
        Assert.Equal([Start, Start.AddDays(2)], occurrences.Select(o => o.Start));

        // Then the whole meeting.
        var change = await _meetings.ApplyCancelAsync(new ItipMessage(ItipMethod.Cancel, [invitation]), _account.Id, Ct);
        Assert.Empty(await _store.ListByUidAsync(_calendar, invitation.Uid, Ct));
        await _events.UndoAsync(change!, Ct);
        Assert.Single(await _store.ListByUidAsync(_calendar, invitation.Uid, Ct));
    }
}

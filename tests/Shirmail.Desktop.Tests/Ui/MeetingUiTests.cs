// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using MimeKit;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Meetings by e-mail, from the calendar and from the reading pane.</summary>
public sealed class MeetingUiTests
{
    private const string Invitation = """
        BEGIN:VCALENDAR
        PRODID:-//Example//Example//EN
        VERSION:2.0
        METHOD:REQUEST
        BEGIN:VEVENT
        DTSTART:20261028T130000Z
        DTEND:20261028T140000Z
        DTSTAMP:20261025T090000Z
        ORGANIZER;CN=Paul Martin:mailto:paul@example.org
        UID:quote-review@example.org
        ATTENDEE;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE;CN=Hélène:mailto:helene@example.org
        LOCATION:Room 2
        SEQUENCE:0
        STATUS:CONFIRMED
        SUMMARY:Quote review
        END:VEVENT
        END:VCALENDAR
        """;

    [AvaloniaFact]
    public void Typing_in_the_participants_field_offers_people_and_enter_invites_one()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 900);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        var page = shell.CalendarPage!;
        var start = page.At(page.Today, 15 * 60);
        _ = page.CreateAsync(start, start.AddHours(1), allDay: false);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);
        var view = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Shirmail.Desktop.Views.EventEditorView>().Single();
        // People are added on demand: the button opens the field, ready to type in.
        UiHarness.Find<Avalonia.Controls.Button>(window, "EventAddPeople").Command!.Execute(null);
        UiHarness.Pump();
        Assert.True(editor.ShowPeople);
        var field = UiHarness.Find<Avalonia.Controls.TextBox>(window, "EventNewAttendee");
        field.Focus();

        window.KeyTextInput("lef");
        UiHarness.WaitUntil(() => view.Suggestions.Count > 0, "people offered");
        Assert.Equal("Jean Lefèvre", view.Suggestions[0].Name);
        UiHarness.Capture(window, "calendar-editor-suggestions");

        window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
        UiHarness.Pump();
        Assert.Equal(["jean.lefevre@example.org"], editor.Attendees.Select(a => a.Attendee.Email));
        Assert.Equal(string.Empty, editor.NewAttendee);
        Assert.Empty(view.Suggestions);

        // Someone already invited is not offered again; Escape closes the list and leaves the editor open.
        window.KeyTextInput("lef");
        UiHarness.Pump();
        UiHarness.Run(() => Task.Delay(300));
        UiHarness.Pump();
        Assert.Empty(view.Suggestions);
        editor.NewAttendee = string.Empty;
        window.KeyTextInput("so");
        UiHarness.WaitUntil(() => view.Suggestions.Count > 0, "people offered");
        window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
        UiHarness.Pump();
        Assert.Empty(view.Suggestions);
        Assert.Same(editor, shell.Overlay);
        window.Close();
    }

    [AvaloniaFact]
    public void The_organizer_invites_people_from_the_editor_and_the_invitation_leaves_by_mail()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 900);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        var page = shell.CalendarPage!;
        var start = page.At(page.Today, 15 * 60);

        var creating = page.CreateAsync(start, start.AddHours(1), allDay: false);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);
        editor.Subject = "Quote review";
        editor.NewAttendee = "Sam <sam@example.org>, bad@, bob@example.org";
        editor.AddAttendeeCommand.Execute(null);
        Assert.Equal(["sam@example.org", "bob@example.org"], editor.Attendees.Select(a => a.Attendee.Email));
        Assert.Equal("bad@", editor.NewAttendee); // the wrong one stays to be corrected
        Assert.True(editor.HasError);
        editor.Attendees[1].RemoveCommand.Execute(null);
        editor.NewAttendee = string.Empty;
        UiHarness.Pump();
        UiHarness.Capture(window, "calendar-editor-people");

        var saving = editor.SaveCommand.ExecuteAsync(null);
        UiHarness.Pump();
        UiHarness.WaitUntil(() => shell.Overlay is NotifyPeopleViewModel, "send question");
        var question = (NotifyPeopleViewModel)shell.Overlay!;
        Assert.Equal("Send the invitation?", question.Title);
        UiHarness.Capture(window, "calendar-send-question");
        question.SendCommand.Execute(null);
        UiHarness.Run(() => saving);
        UiHarness.Run(() => creating);
        UiHarness.WaitUntil(() => harness.Smtp.Sent.Count == 1, "invitation sent");

        var (_, recipients, bytes) = harness.Smtp.Sent[0];
        Assert.Equal(["sam@example.org"], recipients);
        var mime = MimeMessage.Load(new MemoryStream(bytes));
        Assert.Equal("Invitation: Quote review", mime.Subject);
        var calendar = mime.BodyParts.OfType<TextPart>().Single(p => p.ContentType.IsMimeType("text", "calendar"));
        Assert.Equal("REQUEST", calendar.ContentType.Parameters["method"]);
        Assert.Contains("ORGANIZER", calendar.Text, StringComparison.Ordinal);
        Assert.Contains("mailto:helene@example.org", calendar.Text, StringComparison.Ordinal);
        window.Close();
    }

    private static (UiHarness Harness, ShellViewModel Shell, Avalonia.Controls.Window Window, CalendarViewModel Page) OpenCalendar()
    {
        var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 900);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        return (harness, shell, window, shell.CalendarPage!);
    }

    private static CalendarEvent Meeting(CalendarViewModel page, Attendee? organizer = null) => new()
    {
        CalendarId = page.Calendars[0].Calendar.Id,
        Uid = CalendarEvent.NewUid(),
        Title = "Quote review",
        Start = page.At(page.Today, 15 * 60),
        End = page.At(page.Today, 16 * 60),
        TimeZone = "UTC",
        Organizer = organizer,
        Attendees = organizer is null
            ? [new Attendee("sam@example.org", "Sam"), new Attendee("bob@example.org", "Bob")]
            : [new Attendee("helene@example.org", "Hélène") { Status = ParticipationStatus.Accepted }, organizer],
    };

    private static NotifyPeopleViewModel Question(ShellViewModel shell)
    {
        UiHarness.WaitUntil(() => shell.Overlay is NotifyPeopleViewModel, "question to tell the others");
        return (NotifyPeopleViewModel)shell.Overlay!;
    }

    private static string CalendarText(UiHarness harness, int index) =>
        MimeMessage.Load(new MemoryStream(harness.Smtp.Sent[index].Mime)).BodyParts.OfType<TextPart>().Single(p => p.ContentType.IsMimeType("text", "calendar")).Text;

    /// <summary>"Notify participants…": the message editor opens; it is sent from there.</summary>
    private static ComposeViewModel NotifyAndSend(UiHarness harness, ShellViewModel shell, Task change, int sentBefore, Action<ComposeViewModel>? check = null)
    {
        var question = Question(shell);
        Assert.False(question.CanSendDirectly);
        Assert.Equal(("Notify participants…", "Don’t notify"), (question.WriteLabel, question.DontSendLabel));
        question.WriteCommand.Execute(null);
        UiHarness.Run(() => change);
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 1, "message editor");
        var compose = shell.ComposeWindows[0].Compose;
        Assert.True(compose.HasCalendarPart);
        check?.Invoke(compose);
        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => harness.Smtp.Sent.Count == sentBefore + 1 && shell.ComposeWindows.Count == 0, "message sent");
        return compose;
    }

    [AvaloniaFact]
    public void Every_change_of_a_meeting_asks_to_notify_the_participants_even_an_undo()
    {
        var (harness, shell, window, page) = OpenCalendar();
        using var _ = harness;
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(Meeting(page), CancellationToken.None));
        UiHarness.Run(() => page.RefreshAsync(CancellationToken.None));
        var block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Quote review");

        // Moved with the mouse: the question asks whether to notify the participants, by name.
        var moving = page.MoveAsync(block, block.Occurrence.Start.AddHours(1), block.Occurrence.End.AddHours(1));
        var question = Question(shell);
        Assert.Equal("Notify the participants?", question.Title);
        Assert.Equal("You changed this meeting. Do you want to notify the participants (Sam and Bob)? The original invitation opens as a reply to all, with the updated event attached.", question.Message);
        UiHarness.Capture(window, "calendar-update-question");
        NotifyAndSend(harness, shell, moving, 0, compose => Assert.Equal("Sam <sam@example.org>, Bob <bob@example.org>", compose.To));
        Assert.Equal(["sam@example.org", "bob@example.org"], harness.Smtp.Sent[0].Recipients);
        Assert.Contains("SEQUENCE:1", CalendarText(harness, 0), StringComparison.Ordinal);

        // Undone: the question comes again, with a newer version.
        shell.Undo!.UndoCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.Overlay is NotifyPeopleViewModel, "question after undo");
        NotifyAndSend(harness, shell, Task.CompletedTask, 1);
        Assert.Contains("SEQUENCE:2", CalendarText(harness, 1), StringComparison.Ordinal);

        // Only the reminder changed: it concerns the user alone, no question.
        UiHarness.Run(() => page.RefreshAsync(CancellationToken.None));
        block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Quote review");
        var opening = page.OpenCommand.ExecuteAsync(block);
        UiHarness.Pump();
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);
        editor.ChooseReminderCommand.Execute(editor.ReminderChips.Single(c => c.Value == 60));
        UiHarness.Run(() => editor.SaveCommand.ExecuteAsync(null));
        UiHarness.Run(() => opening);
        Assert.Null(shell.Overlay);

        // Deleted: "Don't notify" sends nothing; the event is gone all the same.
        UiHarness.Run(() => page.RefreshAsync(CancellationToken.None));
        block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Quote review");
        var deleting = page.DeleteCommand.ExecuteAsync(block);
        Question(shell).DontSendCommand.Execute(null);
        UiHarness.Run(() => deleting);
        UiHarness.Run(() => page.RefreshAsync(CancellationToken.None));
        Assert.DoesNotContain(page.Days.SelectMany(d => d.Events), b => b.Title == "Quote review");
        Assert.Equal(2, harness.Smtp.Sent.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void A_participant_who_moves_a_meeting_writes_to_the_organizer_and_the_others()
    {
        var (harness, shell, window, page) = OpenCalendar();
        using var _ = harness;
        var calendar = page.Calendars[0].Calendar;
        UiHarness.Run(() => harness.CalendarStore.SaveCalendarAsync(calendar with { Source = CalendarSource.Microsoft }, CancellationToken.None));
        var meeting = Meeting(page, new Attendee("paul@example.org", "Paul Martin")) with
        {
            Attendees = [new Attendee("helene@example.org", "Hélène"), new Attendee("paul@example.org", "Paul Martin"), new Attendee("sam@example.org", "Sam")],
        };
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(meeting, CancellationToken.None));
        UiHarness.Run(() => page.LoadAsync(CancellationToken.None));
        var block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Quote review");

        var moving = page.MoveAsync(block, block.Occurrence.Start.AddHours(1), block.Occurrence.End.AddHours(1));
        var question = Question(shell);
        Assert.Equal("Paul Martin organizes this meeting and your change is only in your calendar. Do you want to notify the participants (Paul Martin and Sam)? The original invitation opens as a reply to all, with your proposal attached.", question.Message);
        UiHarness.Capture(window, "calendar-notify-question");
        NotifyAndSend(harness, shell, moving, 0, compose =>
        {
            Assert.Equal("Paul Martin <paul@example.org>, Sam <sam@example.org>", compose.To);
            Assert.Equal("New proposal: Quote review", compose.Subject); // no original mail on this computer
            compose.Body = "Can we start one hour later?\n\n" + compose.Body;
        });
        Assert.Equal(["paul@example.org", "sam@example.org"], harness.Smtp.Sent[0].Recipients);
        Assert.StartsWith("Can we start one hour later?", MimeMessage.Load(new MemoryStream(harness.Smtp.Sent[0].Mime)).TextBody, StringComparison.Ordinal);
        Assert.Contains("METHOD:COUNTER", CalendarText(harness, 0), StringComparison.Ordinal);

        // Removed from the calendar: declining is written the same way.
        UiHarness.Run(() => page.RefreshAsync(CancellationToken.None));
        block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Quote review");
        NotifyAndSend(harness, shell, page.DeleteCommand.ExecuteAsync(block), 1);
        Assert.Contains("METHOD:REPLY", CalendarText(harness, 1), StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=DECLINED", CalendarText(harness, 1), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void A_received_meeting_moved_here_is_told_in_a_reply_to_its_invitation_with_the_new_ics()
    {
        using var harness = new UiHarness();
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Invitation: Quote review", "You are invited.", UiHarness.Now, calendar: Invitation.Replace("ATTENDEE;ROLE", "ATTENDEE;CN=Sam:mailto:sam@example.org\nATTENDEE;ROLE", StringComparison.Ordinal), messageId: "<invite-1@example.org>");
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 900);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.Subject == "Invitation: Quote review");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasInvitation, "invitation shown");
        UiHarness.Run(() => mailbox.Reading.Invitation!.AcceptCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => harness.Smtp.Sent.Count == 1, "answer sent");

        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        var page = shell.CalendarPage!;
        var stored = UiHarness.Run(() => harness.CalendarStore.ListByUidAsync(page.Calendars[0].Calendar.Id, "quote-review@example.org", CancellationToken.None)).Single();
        UiHarness.Run(() => page.GoToDateCommand.ExecuteAsync(DateOnly.FromDateTime(stored.Start.UtcDateTime)));
        var block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Quote review");

        var moving = page.MoveAsync(block, block.Occurrence.Start.AddHours(2), block.Occurrence.End.AddHours(2));
        var compose = NotifyAndSend(harness, shell, moving, 1, compose =>
        {
            // The original invitation, answered to all: its subject, its thread, quoted under the change.
            Assert.Equal("Re: Invitation: Quote review", compose.Subject);
            Assert.Equal("Paul Martin <paul@example.org>, Sam <sam@example.org>", compose.To);
            Assert.Contains("You are invited.", compose.Body, StringComparison.Ordinal);
            Assert.Equal("invite.ics", compose.CalendarPartName);
            UiHarness.Pump();
            UiHarness.Capture(Assert.Single(window.ChildWindows), "calendar-notify-reply");
        });

        var sent = MimeMessage.Load(new MemoryStream(harness.Smtp.Sent[1].Mime));
        Assert.Equal("Re: Invitation: Quote review", sent.Subject);
        Assert.Equal("invite-1@example.org", sent.InReplyTo);
        Assert.Equal(["paul@example.org", "sam@example.org"], harness.Smtp.Sent[1].Recipients);
        Assert.Contains("METHOD:COUNTER", CalendarText(harness, 1), StringComparison.Ordinal);
        Assert.Contains("UID:quote-review@example.org", CalendarText(harness, 1), StringComparison.Ordinal);
        Assert.Contains(sent.Attachments, a => a.ContentType.Name == "invite.ics" || a.ContentDisposition?.FileName == "invite.ics");
        window.Close();
    }

    [AvaloniaFact]
    public void A_microsoft_meeting_the_user_organizes_is_told_with_the_updated_event_attached()
    {
        var (harness, shell, window, page) = OpenCalendar();
        using var _ = harness;
        var calendar = page.Calendars[0].Calendar;
        UiHarness.Run(() => harness.CalendarStore.SaveCalendarAsync(calendar with { Source = CalendarSource.Microsoft }, CancellationToken.None));
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(Meeting(page), CancellationToken.None));
        UiHarness.Run(() => page.LoadAsync(CancellationToken.None));
        var block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Quote review");

        NotifyAndSend(harness, shell, page.MoveAsync(block, block.Occurrence.Start.AddHours(1), block.Occurrence.End.AddHours(1)), 0);
        var mime = MimeMessage.Load(new MemoryStream(harness.Smtp.Sent[0].Mime));
        Assert.Equal("Updated invitation: Quote review", mime.Subject);
        Assert.Contains("METHOD:REQUEST", CalendarText(harness, 0), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void A_reminder_pressed_opens_the_event_with_the_mail_that_brought_it()
    {
        using var harness = new UiHarness();
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Invitation: Quote review", "You are invited.", UiHarness.Now, calendar: Invitation);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 900);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.Subject == "Invitation: Quote review");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasInvitation, "invitation shown");
        UiHarness.Run(() => mailbox.Reading.Invitation!.AcceptCommand.ExecuteAsync(null));

        // The meeting soon, with a reminder: it comes as a notification.
        var calendars = UiHarness.Run(() => harness.CalendarStore.ListCalendarsAsync(CancellationToken.None));
        var stored = UiHarness.Run(() => harness.CalendarStore.ListByUidAsync(calendars[0].Id, "quote-review@example.org", CancellationToken.None)).Single();
        var start = harness.Time.GetUtcNow().AddMinutes(20);
        UiHarness.Run(() => harness.CalendarStore.SaveEventAsync(stored with { Start = start, End = start.AddHours(1), Reminders = [TimeSpan.FromMinutes(15)] }, CancellationToken.None));
        UiHarness.Run(() => shell.CheckRemindersAsync(CancellationToken.None));
        harness.Time.Advance(TimeSpan.FromMinutes(6));
        UiHarness.Run(() => shell.CheckRemindersAsync(CancellationToken.None));
        Assert.True(shell.Toast!.CanOpen);
        Assert.True(shell.Toast.Stays); // a reminder waits to be seen
        UiHarness.Pump();
        UiHarness.Capture(window, "calendar-reminder-open");

        // Pressed: the event in its window, with the invitation beside it.
        shell.OpenToastCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.EventWindows.Count == 1 && shell.EventWindows[0].IsMailSearched, "event window");
        var opened = shell.EventWindows[0];
        Assert.Null(shell.Toast);
        Assert.Equal("Quote review", opened.Title);
        Assert.Equal("Room 2", opened.Location);
        Assert.Equal("helene@example.org", opened.CalendarText);
        Assert.Equal(["Paul Martin", "Hélène"], opened.People.Select(p => p.Label));
        Assert.Equal("Organizer", opened.People[0].StatusText);
        Assert.True(opened.HasMail);
        Assert.Equal("Invitation: Quote review", opened.Message!.Subject);
        var eventWindow = window.ChildWindows.OfType<Views.EventWindow>().Single();
        UiHarness.WaitUntil(() => opened.Reading!.IsLoaded, "mail shown");
        UiHarness.Pump();
        UiHarness.Capture(eventWindow, "event-window");

        // The system notification pressed: the same window comes back, not a second one.
        harness.Notifier.LastClicked!.Invoke();
        UiHarness.Pump();
        Assert.Single(shell.EventWindows);

        // Reply all, from the event: the invitation answered.
        UiHarness.Run(() => opened.ReplyAllCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 1, "reply");
        Assert.Equal("Re: Invitation: Quote review", shell.ComposeWindows[0].Compose.Subject);
        window.Close();
    }

    [AvaloniaFact]
    public void An_invitation_received_is_answered_from_the_reading_pane()
    {
        using var harness = new UiHarness();
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Invitation: Quote review", "You are invited.", UiHarness.Now, calendar: Invitation);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 900);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.Subject == "Invitation: Quote review");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasInvitation, "invitation shown");

        var card = mailbox.Reading.Invitation!;
        Assert.True(card.CanAnswer);
        Assert.Equal("Quote review", card.Title);
        Assert.Equal("From Paul Martin", card.OrganizerText);
        Assert.True(card.SendReply);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Avalonia.Controls.Border>(window, "InvitationCard").IsVisible);
        UiHarness.Capture(window, "reading-invitation");

        UiHarness.Run(() => card.AcceptCommand.ExecuteAsync(null));
        Assert.True(card.IsAccepted);
        Assert.Equal("You accepted. The meeting is in your calendar.", card.StatusText);
        UiHarness.WaitUntil(() => harness.Smtp.Sent.Count == 1, "answer sent");
        var (_, recipients, bytes) = harness.Smtp.Sent[0];
        Assert.Equal(["paul@example.org"], recipients);
        var reply = MimeMessage.Load(new MemoryStream(bytes));
        Assert.Equal("Accepted: Quote review", reply.Subject);
        Assert.Contains("PARTSTAT=ACCEPTED", reply.BodyParts.OfType<TextPart>().Single(p => p.ContentType.IsMimeType("text", "calendar")).Text, StringComparison.Ordinal);
        UiHarness.Capture(window, "reading-invitation-accepted");

        // The meeting is in the calendar.
        var calendars = UiHarness.Run(() => harness.CalendarStore.ListCalendarsAsync(CancellationToken.None));
        var stored = UiHarness.Run(() => harness.CalendarStore.ListByUidAsync(calendars[0].Id, "quote-review@example.org", CancellationToken.None));
        Assert.Equal(ParticipationStatus.Accepted, Assert.Single(stored).Attendees.Single(a => a.Is("helene@example.org")).Status);
        window.Close();
    }
}

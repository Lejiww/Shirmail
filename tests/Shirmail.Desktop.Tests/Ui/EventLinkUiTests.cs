// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The web addresses written in an event received by invitation open from the calendar.</summary>
public sealed class EventLinkUiTests
{
    private const string MeetingLink = "https://meet.example.org/quote-review";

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
        DESCRIPTION:Join the call: https://meet.example.org/quote-review.\nAgenda on www.example.org/agenda
        SEQUENCE:0
        STATUS:CONFIRMED
        SUMMARY:Quote review
        END:VEVENT
        END:VCALENDAR
        """;

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("fr")]
    public void A_link_in_an_accepted_invitation_opens_from_the_event_editor(string language)
    {
        using var harness = new UiHarness(language);
        var (shell, window) = AcceptInvitation(harness);
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        var page = shell.CalendarPage!;
        UiHarness.Run(() => page.RefreshAsync(CancellationToken.None));
        var block = page.Days.SelectMany(d => d.Events).Single(b => b.Title == "Quote review");
        var opening = page.OpenCommand.ExecuteAsync(block);
        UiHarness.WaitUntil(() => shell.Overlay is EventEditorViewModel, "editor");
        var editor = Assert.IsType<EventEditorViewModel>(shell.Overlay);

        // The notes stay plain text to edit; their addresses are offered as links under them, the full stop left out.
        Assert.Equal([MeetingLink, "https://www.example.org/agenda"], editor.Links.Select(l => l.Address));
        Assert.Equal(MeetingLink, editor.Links[0].Text);
        var links = UiHarness.Find<ItemsControl>(window, "EventLinks");
        Assert.True(UiHarness.Find<Grid>(window, "EventLinksRow").IsEffectivelyVisible);
        Assert.Equal(2, links.GetVisualDescendants().OfType<Button>().Count());
        UiHarness.Find<Grid>(window, "EventLinksRow").BringIntoView();
        UiHarness.Pump();
        UiHarness.Capture(window, $"event-editor-links-{language}");

        // A click shows the address first: refused, nothing opens and the editor comes back.
        var opened = new List<Uri>();
        shell.OpenWebRequested += (_, uri) => opened.Add(uri);
        Answer(shell, window, confirm: false);
        Assert.Empty(opened);
        Assert.Same(editor, shell.Overlay);

        // Agreed: the browser opens on it, and the editor is still there.
        Answer(shell, window, confirm: true);
        Assert.Equal(MeetingLink, Assert.Single(opened).AbsoluteUri);
        Assert.Same(editor, shell.Overlay);

        // A link typed in the place shows at once; removed from the notes, it goes.
        editor.Location = "https://meet.example.org/room-2";
        Assert.Equal("https://meet.example.org/room-2", editor.Links[0].Address);
        editor.Location = string.Empty;
        editor.Description = "No link any more.";
        Assert.False(editor.HasLinks);
        UiHarness.Pump();
        Assert.False(UiHarness.Find<Grid>(window, "EventLinksRow").IsVisible);

        editor.CancelCommand.Execute(null);
        UiHarness.Run(() => opening);
        window.Close();
    }

    [AvaloniaFact]
    public void A_link_in_the_notes_of_an_event_window_opens_on_a_click()
    {
        using var harness = new UiHarness();
        var (shell, window) = AcceptInvitation(harness);
        var calendars = UiHarness.Run(() => harness.CalendarStore.ListCalendarsAsync(CancellationToken.None));
        var stored = UiHarness.Run(() => harness.CalendarStore.ListByUidAsync(calendars[0].Id, "quote-review@example.org", CancellationToken.None)).Single();
        UiHarness.Run(() => shell.OpenEventAsync(new Domain.Calendar.EventOccurrence(stored, stored.Start, stored.End)));
        UiHarness.WaitUntil(() => shell.EventWindows.Count == 1 && shell.EventWindows[0].IsMailSearched, "event window");
        var eventWindow = window.ChildWindows.OfType<Views.EventWindow>().Single();
        UiHarness.Pump();

        // The address is underlined in the notes.
        var notes = UiHarness.Find<LinkTextBlock>(eventWindow, "EventWindowNotes");
        Assert.Equal([MeetingLink, "https://www.example.org/agenda"], notes.Links.Select(l => l.Address));
        var underlined = notes.Inlines!.OfType<Run>().Where(r => r.TextDecorations is not null).Select(r => r.Text);
        Assert.Equal([MeetingLink, "www.example.org/agenda"], underlined);
        UiHarness.Capture(eventWindow, "event-window-links");

        // A click on it asks first, then opens it; a click beside it opens nothing.
        var opened = new List<Uri>();
        shell.OpenWebRequested += (_, uri) => opened.Add(uri);
        var link = notes.Links[0];
        var box = notes.TextLayout.HitTestTextRange(link.Start, link.Length).First();
        var point = notes.TranslatePoint(new Point(box.X + notes.Padding.Left + 4, box.Y + notes.Padding.Top + (box.Height / 2)), eventWindow)!.Value;
        eventWindow.MouseDown(point, MouseButton.Left);
        eventWindow.MouseUp(point, MouseButton.Left);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.WaitUntil(() => opened.Count == 1, "link opened");
        Assert.Equal(MeetingLink, opened[0].AbsoluteUri);

        var beside = notes.TranslatePoint(new Point(2, notes.Bounds.Height - 2), eventWindow)!.Value;
        eventWindow.MouseDown(beside, MouseButton.Left);
        eventWindow.MouseUp(beside, MouseButton.Left);
        UiHarness.Pump();
        Assert.IsNotType<ConfirmViewModel>(shell.Overlay);
        Assert.Single(opened);
        window.Close();
    }

    /// <summary>The invitation received, then accepted from the reading pane: the event is in the calendar.</summary>
    private static (ShellViewModel Shell, Views.MainWindow Window) AcceptInvitation(UiHarness harness)
    {
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Invitation: Quote review", "You are invited.", UiHarness.Now, calendar: Invitation);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell, width: 1500, height: 900);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.Subject == "Invitation: Quote review");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasInvitation, "invitation shown");
        UiHarness.Run(() => mailbox.Reading.Invitation!.AcceptCommand.ExecuteAsync(null));

        // Moved to today, so that the calendar shows it.
        var calendars = UiHarness.Run(() => harness.CalendarStore.ListCalendarsAsync(CancellationToken.None));
        var stored = UiHarness.Run(() => harness.CalendarStore.ListByUidAsync(calendars[0].Id, "quote-review@example.org", CancellationToken.None)).Single();
        var start = harness.Time.GetUtcNow().AddHours(1);
        UiHarness.Run(() => harness.CalendarStore.SaveEventAsync(stored with { Start = start, End = start.AddHours(1) }, CancellationToken.None));
        return (shell, window);
    }

    /// <summary>The first link under the notes clicked, then the question about its address answered.</summary>
    private static void Answer(ShellViewModel shell, Window window, bool confirm)
    {
        UiHarness.Pump();
        var link = UiHarness.Find<ItemsControl>(window, "EventLinks").GetVisualDescendants().OfType<Button>().First();
        link.Command!.Execute(link.CommandParameter);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        var dialog = (ConfirmViewModel)shell.Overlay!;
        (confirm ? dialog.ConfirmCommand : dialog.CancelCommand).Execute(null);
        UiHarness.Pump();
        Assert.True(shell.Overlay is EventEditorViewModel, shell.Overlay?.GetType().Name ?? "null");
    }
}

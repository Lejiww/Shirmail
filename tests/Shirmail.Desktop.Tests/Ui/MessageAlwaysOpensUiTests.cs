// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Microsoft.Data.Sqlite;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>A message opens whatever it holds, or says it cannot: it never stays on "Loading message…".</summary>
public sealed class MessageAlwaysOpensUiTests
{
    private static readonly AttachmentInfo Plan = new("Plan.pdf", "application/pdf", 2048, "2");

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
        SEQUENCE:0
        STATUS:CONFIRMED
        SUMMARY:Quote review
        END:VEVENT
        END:VCALENDAR
        """;

    private static (UiHarness Harness, MailboxViewModel Mailbox) Open(Action<TestMailServer> fill)
    {
        var harness = new UiHarness { WebView = new HtmlEditorSupport(true, "editor.html", Path.GetTempPath(), "reader.html") };
        fill(harness.Server);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        return (harness, shell.Mailbox!);
    }

    private static ReadingViewModel Read(MailboxViewModel mailbox, string subject, ReadingState state = ReadingState.Loaded)
    {
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Subject.Contains(subject, StringComparison.Ordinal));
        UiHarness.WaitUntil(() => mailbox.Reading.State == state && mailbox.Reading.Message == mailbox.SelectedMessage, $"message {state}");
        UiHarness.Pump();
        return mailbox.Reading;
    }

    [AvaloniaFact]
    public void An_answer_with_an_emoji_opens_in_its_conversation()
    {
        var start = UiHarness.Now.AddDays(-2);
        var (harness, mailbox) = Open(server =>
        {
            server["INBOX"].Add("Paul Martin", "paul@example.org", "Planning", "Bonjour \U0001F384", start, seen: true, messageId: "p1@example.org");
            server["Sent"].Add("Hélène", "helene@example.org", "RE: Planning", "Voici le plan.", start.AddHours(1), seen: true, messageId: "p2@example.org", inReplyTo: "p1@example.org");
            server["INBOX"].Add("Paul Martin", "paul@example.org", "RE: Planning", "Bien reçu \U0001F642", start.AddHours(2), seen: true, attachments: [Plan], messageId: "p3@example.org", inReplyTo: "p2@example.org",
                html: "<div>Bien reçu \U0001F642</div><div>À jeudi&nbsp;! &#128077;</div>");
        });
        using var _ = harness;

        var reading = Read(mailbox, "Planning");
        UiHarness.WaitUntil(() => reading.Earlier.Count == 2, "conversation loaded");
        var focused = reading.BuildThreadPage().Items[^1];
        Assert.Equal("loaded", focused.State);
        Assert.Contains("\U0001F642", focused.Html, StringComparison.Ordinal);
        Assert.NotEmpty(focused.Files);

        // The others of the conversation unfold too.
        UiHarness.Run(() => reading.ExpandAllAsync(true));
        UiHarness.WaitUntil(() => reading.BuildThreadPage().Items.All(i => i is { Expanded: true, State: "loaded" }), "all unfolded");
        Assert.Equal("Bonjour \U0001F384", reading.BuildThreadPage().Items[0].Text);
    }

    [AvaloniaFact]
    public void A_message_that_fails_to_load_says_so_and_opens_once_it_can()
    {
        var start = UiHarness.Now.AddDays(-2);
        var (harness, mailbox) = Open(server =>
        {
            server.ContentFailure = new InvalidOperationException("Broken");
            server["INBOX"].Add("Paul Martin", "paul@example.org", "Planning", "Un.", start, seen: true, messageId: "p1@example.org");
            server["INBOX"].Add("Paul Martin", "paul@example.org", "RE: Planning", "Deux.", start.AddHours(1), seen: true, messageId: "p2@example.org", inReplyTo: "p1@example.org");
            server["INBOX"].Add("Emma Laurent", "emma@example.org", "Devis", "Trois.", start.AddHours(2), seen: true);
        });
        using var _ = harness;

        var reading = Read(mailbox, "Planning", ReadingState.Unavailable);
        Assert.Equal(harness.Localizer["reading.unavailable"], reading.ErrorText);
        var focused = reading.BuildThreadPage().Items[^1];
        Assert.Equal(("unavailable", reading.ErrorText), (focused.State, focused.Error));

        harness.Server.ContentFailure = null;
        Read(mailbox, "Devis");
        Assert.Equal("Deux.", Read(mailbox, "Planning").Body);
    }

    [AvaloniaFact]
    public void An_invitation_that_cannot_be_read_does_not_hide_its_message()
    {
        var (harness, mailbox) = Open(server =>
            server["INBOX"].Add("Paul Martin", "paul@example.org", "Quote review", "You are invited.", UiHarness.Now, seen: true, attachments: [Plan], calendar: Invitation));
        using var _ = harness;
        using (var connection = new SqliteConnection($"Data Source={harness.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys = OFF; DROP TABLE calendar_events; DROP TABLE calendars;";
            command.ExecuteNonQuery();
        }

        var reading = Read(mailbox, "Quote review");
        Assert.Equal("You are invited.", reading.Body);
        Assert.True(reading.HasAttachments);
        Assert.False(reading.HasInvitation);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Reading pane with the system web view: fixed header, notices above, body alone in its
/// area, reply bar at the bottom; the built-in renderer takes over when the web view cannot start
/// (always the case in headless tests). The page itself is verified on screen.
/// </summary>
public sealed class WebReaderUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, MailboxViewModel Mailbox) Open()
    {
        var harness = new UiHarness { WebView = new HtmlEditorSupport(true, "editor.html", Path.GetTempPath(), "reader.html") };
        var start = UiHarness.Now.AddDays(-2);
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Visite du chantier", "Pouvez-vous passer jeudi ?", start, seen: true, messageId: "v1@example.org");
        harness.Server["Sent"].Add("Hélène", "helene@example.org", "Re: Visite du chantier", "Jeudi 14 h, c'est noté.", start.AddHours(2), seen: true, messageId: "v2@example.org", inReplyTo: "v1@example.org");
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Re: Visite du chantier", "Parfait, à jeudi.", start.AddHours(3), seen: true, messageId: "v3@example.org", inReplyTo: "v2@example.org");
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        return (harness, shell, window, shell.Mailbox!);
    }

    [AvaloniaFact]
    public void Each_part_of_a_message_shows_only_its_own_content()
    {
        var all = new MessageContentView { Part = MessagePart.All };
        Assert.True(all.FindControl<StackPanel>("InlineContent")!.IsVisible);
        Assert.True(all.FindControl<StackPanel>("InlineBody")!.IsVisible);
        Assert.False(all.FindControl<Panel>("FillBody")!.IsVisible);

        // Above the web view: states, notices and attachments, never the body.
        var notices = new MessageContentView { Part = MessagePart.Notices };
        Assert.True(notices.FindControl<StackPanel>("InlineContent")!.IsVisible);
        Assert.False(notices.FindControl<StackPanel>("InlineBody")!.IsVisible);
        Assert.False(notices.FindControl<Panel>("FillBody")!.IsVisible);

        // The body alone, filling its area.
        var body = new MessageContentView { Part = MessagePart.Body };
        Assert.False(body.FindControl<StackPanel>("InlineContent")!.IsVisible);
        Assert.True(body.FindControl<Panel>("FillBody")!.IsVisible);
    }

    [AvaloniaFact]
    public void A_text_message_shows_in_the_web_view_page_and_in_a_text_block_only_without_it()
    {
        var harness = new UiHarness { WebView = new HtmlEditorSupport(true, "editor.html", Path.GetTempPath(), "reader.html") };
        using var _ = harness;
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Plan du chantier", "Le plan : https://plans.example.org/chantier", UiHarness.Now, seen: true);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var reading = shell.Mailbox!.Reading;
        shell.Mailbox.SelectedMessage = shell.Mailbox.Messages.Single(m => m.Subject == "Plan du chantier");
        UiHarness.WaitUntil(() => reading.IsLoaded, "message loaded");

        // The page of the web view shows the text: the system selects, copies and shares it, and its addresses are links.
        Assert.True(reading.UsesWebView);
        Assert.True(reading.ShowText);
        Assert.True(reading.ShowHtmlArea);
        Assert.False(reading.ShowTextArea);

        // No web view: the text block of the application takes over.
        reading.OnWebViewFailed();
        Assert.True(reading.ShowTextArea);
        Assert.False(reading.ShowHtmlArea);
    }

    [AvaloniaFact]
    public void Web_view_that_cannot_start_hands_the_message_to_the_built_in_renderer()
    {
        var (harness, shell, window, mailbox) = Open();
        using var _ = harness;
        harness.Server["INBOX"].Add("Newsletter Tech", "news@tech.example.org", "Les nouveautés", "Texte.", UiHarness.Now, html: TestMailServer.NewsletterHtml, seen: true);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Sender == "Newsletter Tech");

        // Headless: no web view backend, so the reader steps back and the whole message scrolls again.
        UiHarness.WaitUntil(() => !mailbox.Reading.UsesWebView && mailbox.Reading.IsLoaded, "built-in renderer");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ScrollViewer>(window, "BodyScroll").IsVisible);
        Assert.False(UiHarness.Find<Grid>(window, "WebLayout").IsVisible);
        var content = UiHarness.Find<MessageContentView>(window, "MessageContent");
        Assert.Equal(mailbox.Reading.Html, UiHarness.Find<TheArtOfDev.HtmlRenderer.Avalonia.HtmlLabel>(content, "HtmlBody").Text);
        window.Close();
    }

    [AvaloniaFact]
    public void A_conversation_reads_as_cards_oldest_first_with_the_selected_message_open()
    {
        var (harness, _, _, mailbox) = Open();
        using var _ = harness;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Subject.Contains("Visite du chantier", StringComparison.Ordinal));
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasEarlier, "conversation loaded");

        var page = mailbox.Reading.BuildThreadPage();
        Assert.Equal(["Paul Martin", "Hélène", "Paul Martin"], page.Items.Select(i => i.Sender));
        Assert.Equal([false, false, true], page.Items.Select(i => i.Expanded));
        var focused = page.Items[^1];
        Assert.True(focused.Focused);
        Assert.Equal("Parfait, à jeudi.", focused.Text);
        Assert.Equal("3 messages", page.Texts.Count);
        Assert.True(page.Actions);

        // A card unfolds in place: the selected message stays, the earlier one loads under its header.
        var first = page.Items[0].Id;
        UiHarness.Run(() => mailbox.Reading.ToggleCardAsync(first));
        UiHarness.WaitUntil(() => mailbox.Reading.BuildThreadPage().Items[0] is { Expanded: true, State: "loaded" }, "earlier message unfolded");
        page = mailbox.Reading.BuildThreadPage();
        Assert.Equal("Pouvez-vous passer jeudi ?", page.Items[0].Text);
        Assert.Equal("Parfait, à jeudi.", page.Items[^1].Text);
        Assert.Equal("Parfait, à jeudi.", mailbox.Reading.Body);

        // Folded again, then everything unfolded at once.
        UiHarness.Run(() => mailbox.Reading.ToggleCardAsync(first));
        Assert.False(mailbox.Reading.BuildThreadPage().Items[0].Expanded);
        UiHarness.Run(() => mailbox.Reading.ExpandAllAsync(true));
        UiHarness.WaitUntil(() => mailbox.Reading.BuildThreadPage().Items.All(i => i is { Expanded: true, State: "loaded" }), "all unfolded");

        // An id the page made up opens nothing.
        UiHarness.Run(() => mailbox.Reading.ToggleCardAsync("999999"));
        UiHarness.Run(() => mailbox.Reading.OpenCardAttachmentAsync(first, 7, save: false));
    }

    [AvaloniaFact]
    public void Reply_from_an_earlier_card_answers_that_message()
    {
        var (harness, shell, window, mailbox) = Open();
        using var _ = harness;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Subject.Contains("Visite du chantier", StringComparison.Ordinal));
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasEarlier, "conversation loaded");
        var first = mailbox.Reading.BuildThreadPage().Items[0].Id;

        // Not loaded yet: nothing to quote, so nothing opens.
        mailbox.Reading.RequestCardAction(first, ThreadAction.Reply);
        Assert.Empty(shell.ComposeWindows);

        UiHarness.Run(() => mailbox.Reading.ToggleCardAsync(first));
        UiHarness.WaitUntil(() => mailbox.Reading.Earlier[0].Reading is { IsLoaded: true }, "earlier message loaded");
        mailbox.Reading.RequestCardAction(first, ThreadAction.Reply);

        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 1, "reply opened from the card");
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        Assert.Equal("Visite du chantier", compose.Subject.Replace("Re: ", string.Empty, StringComparison.Ordinal));
        Assert.Contains("> Pouvez-vous passer jeudi ?", compose.Body, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Long_conversations_fold_their_older_messages_into_one_line()
    {
        var harness = new UiHarness { WebView = new HtmlEditorSupport(true, "editor.html", Path.GetTempPath(), "reader.html") };
        using var _ = harness;
        var start = UiHarness.Now.AddDays(-3);
        string? previous = null;
        for (var i = 1; i <= 7; i++)
        {
            harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", i == 1 ? "Planning" : "Re: Planning", $"Message {i}", start.AddHours(i), seen: true, messageId: $"p{i}@example.org", inReplyTo: previous);
            previous = $"p{i}@example.org";
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Subject.Contains("Planning", StringComparison.Ordinal));
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.Earlier.Count == 6, "conversation loaded");

        // The first message, a line for the next three, the last two before the one selected.
        var page = mailbox.Reading.BuildThreadPage();
        Assert.Equal(["message", "older", "message", "message", "message"], page.Items.Select(i => i.Kind));
        Assert.Equal("3 older messages", page.Items[1].Snippet);
        Assert.Equal("Message 1", page.Items[0].Snippet);

        mailbox.Reading.ShowOlder();
        Assert.Equal(7, mailbox.Reading.BuildThreadPage().Items.Count);
        window.Close();
    }

    [Fact]
    public void Page_requests_keep_only_known_fields_within_bounds()
    {
        var file = ReaderMessage.Parse("{\"type\":\"file\",\"id\":\"42\",\"index\":2,\"save\":true}");
        Assert.Equal(("file", "42", 2, true), (file.Type, file.Id, file.Index, file.Save));

        var odd = ReaderMessage.Parse("{\"type\":\"file\",\"id\":\"" + new string('9', 40) + "\",\"index\":-3,\"action\":\"" + new string('x', 30) + "\"}");
        Assert.Null(odd.Id);
        Assert.Equal(-1, odd.Index);
        Assert.Null(odd.Action);
    }
}

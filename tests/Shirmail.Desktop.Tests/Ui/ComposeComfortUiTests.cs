// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Writing comforts: forgotten attachment reminder, automatic local save, files from the editor page.</summary>
public sealed class ComposeComfortUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, ComposeWindowViewModel ComposeWindow) OpenCompose()
    {
        var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        return (harness, shell, window, Assert.Single(shell.ComposeWindows));
    }

    [AvaloniaFact]
    public void Mentioned_attachment_is_recalled_quietly_and_the_file_picker_is_one_click_away()
    {
        var (harness, shell, window, composeWindow) = OpenCompose();
        using var _ = harness;
        var compose = composeWindow.Compose;
        var editor = Assert.Single(window.ChildWindows);
        compose.To = "ada@example.org";
        compose.Subject = "Devis";
        compose.Body = "Bonjour,\n\nVous trouverez le devis ci-joint.";
        UiHarness.Pump();

        Assert.True(UiHarness.Find<Border>(editor, "AttachmentReminder").IsVisible);
        Assert.True(UiHarness.Find<TextBlock>(editor, "AttachmentReminderText").IsVisible);
        UiHarness.Capture(editor, "compose-attachment-reminder");

        // Send waits: the note now offers to send anyway.
        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        Assert.Empty(harness.Smtp.Sent);
        Assert.True(compose.IsAttachmentReminderBlocking);
        Assert.True(UiHarness.Find<Button>(editor, "SendWithoutAttachmentButton").IsVisible);
        UiHarness.Capture(editor, "compose-attachment-reminder-send");

        // The picker opens from the note; once a file is there, the note goes away.
        harness.Files.ToPick.Add(new PickedFile("devis.pdf", "application/pdf", [1, 2, 3]));
        UiHarness.Run(() => compose.AttachCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.False(UiHarness.Find<Border>(editor, "AttachmentReminder").IsVisible);

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        Assert.Single(harness.Smtp.Sent);
        window.Close();
    }

    [AvaloniaFact]
    public void The_message_can_go_without_the_attachment_and_the_reminder_can_be_hidden()
    {
        var (harness, shell, window, composeWindow) = OpenCompose();
        using var _ = harness;
        var compose = composeWindow.Compose;
        compose.To = "ada@example.org";
        compose.Subject = "Report";
        compose.Body = "The report is attached.";
        compose.DismissAttachmentReminderCommand.Execute(null);
        Assert.False(compose.ShowsAttachmentReminder);

        compose.Body = "The report is attached, see the attachment.";
        Assert.False(compose.ShowsAttachmentReminder);
        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        Assert.Single(harness.Smtp.Sent);
        window.Close();

        var (harness2, _, window2, composeWindow2) = OpenCompose();
        using var __ = harness2;
        var other = composeWindow2.Compose;
        other.To = "ada@example.org";
        other.Subject = "Report";
        other.Body = "Report attached.";
        UiHarness.Run(() => other.SendCommand.ExecuteAsync(null));
        Assert.Empty(harness2.Smtp.Sent);
        UiHarness.Run(() => other.SendWithoutAttachmentCommand.ExecuteAsync(null));
        Assert.Single(harness2.Smtp.Sent);
        window2.Close();
    }

    [AvaloniaFact]
    public void Draft_is_saved_locally_every_ten_seconds_and_never_brought_back_after_sending()
    {
        var (harness, shell, window, composeWindow) = OpenCompose();
        using var _ = harness;
        var compose = composeWindow.Compose;
        var account = shell.Mailbox!.Account;
        Assert.Equal(TimeSpan.FromSeconds(10), ComposeViewModel.AutoSaveInterval);

        UiHarness.Run(compose.AutoSaveAsync);
        Assert.Empty(UiHarness.Run(() => harness.Composer.ListAsync(account.Id, CancellationToken.None)));

        compose.To = "ada@example.org";
        compose.Subject = "Brouillon";
        compose.Body = "Premier jet";
        UiHarness.Run(compose.AutoSaveAsync);
        var saved = Assert.Single(UiHarness.Run(() => harness.Composer.ListAsync(account.Id, CancellationToken.None)));
        Assert.Equal("Premier jet", saved.Body);
        Assert.StartsWith("Draft saved on this computer at ", compose.StatusText, StringComparison.Ordinal);

        compose.Body = "Second jet";
        UiHarness.Run(compose.AutoSaveAsync);
        saved = Assert.Single(UiHarness.Run(() => harness.Composer.ListAsync(account.Id, CancellationToken.None)));
        Assert.Equal("Second jet", saved.Body);

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        compose.Body = "Changed after sending";
        UiHarness.Run(compose.AutoSaveAsync);
        Assert.Empty(UiHarness.Run(() => harness.Composer.ListAsync(account.Id, CancellationToken.None)));
        Assert.Single(harness.Smtp.Sent);
        window.Close();
    }

    [AvaloniaFact]
    public void A_slip_in_a_recipient_domain_is_offered_before_sending_and_corrected_in_one_click()
    {
        var (harness, shell, window, composeWindow) = OpenCompose();
        using var _ = harness;
        var compose = composeWindow.Compose;
        var editor = Assert.Single(window.ChildWindows);
        compose.To = "Ada <ada@gmial.com>, bob@example.org";
        compose.Subject = "Hello";
        compose.Body = "Hi";

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.Empty(harness.Smtp.Sent);
        Assert.True(UiHarness.Find<Border>(editor, "RecipientFixNote").IsVisible);
        Assert.Equal("Did you mean ada@gmail.com?", UiHarness.Find<TextBlock>(editor, "RecipientFixText").Text);
        UiHarness.Capture(editor, "compose-recipient-typo");

        UiHarness.Run(() => compose.FixRecipientsAndSendCommand.ExecuteAsync(null));
        var sent = Assert.Single(harness.Smtp.Sent);
        Assert.Equal(["ada@gmail.com", "bob@example.org"], sent.Recipients);
        window.Close();
    }

    [AvaloniaFact]
    public void An_unusual_domain_can_be_kept_as_typed()
    {
        var (harness, shell, window, composeWindow) = OpenCompose();
        using var _ = harness;
        var compose = composeWindow.Compose;
        compose.To = "ada@gmial.com";
        compose.Subject = "Hello";
        compose.Body = "Hi";

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        Assert.True(compose.ShowsRecipientFix);
        UiHarness.Run(() => compose.KeepRecipientsAndSendCommand.ExecuteAsync(null));
        Assert.Equal(["ada@gmial.com"], Assert.Single(harness.Smtp.Sent).Recipients);
        window.Close();
    }

    [AvaloniaFact]
    public void Send_and_archive_sends_the_reply_and_takes_the_message_off_the_inbox()
    {
        var harness = new UiHarness();
        using var _ = harness;
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var answered = mailbox.Messages[0];
        mailbox.SelectedMessage = answered;
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");

        shell.NewMessageCommand.Execute(null);
        Assert.False(Assert.Single(shell.ComposeWindows).Compose.CanSendAndArchive, "a new message answers nothing");
        UiHarness.Run(() => Assert.Single(shell.ComposeWindows).Compose.DiscardCommand.ExecuteAsync(null));

        UiHarness.Run(() => mailbox.ReplyCommand.ExecuteAsync(null));
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        UiHarness.Pump();
        Assert.True(compose.CanSendAndArchive);
        Assert.True(UiHarness.Find<Button>(Assert.Single(window.ChildWindows), "SendAndArchiveButton").IsVisible);
        UiHarness.Capture(Assert.Single(window.ChildWindows), "compose-reply-send-archive");

        UiHarness.Run(() => compose.SendAndArchiveCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => !mailbox.Messages.Contains(answered), "answered message archived");
        Assert.Single(harness.Smtp.Sent);
        window.Close();
    }

    [Theory]
    [InlineData("{\"type\":\"attach\",\"name\":\"..\\\\..\\\\Windows\\\\evil.exe\",\"data\":\"AQID\"}", "evil.exe", 3)]
    [InlineData("{\"type\":\"attach\",\"name\":\"rapport.pdf\",\"data\":\"AQID\"}", "rapport.pdf", 3)]
    [InlineData("{\"type\":\"attach\",\"name\":\"\",\"data\":\"AQID\"}", "pasted", 3)]
    public void File_from_the_editor_page_gets_a_bare_name_and_its_type_from_it(string json, string name, int size)
    {
        var file = EditorMessage.Parse(json).ToAttachment("pasted");
        Assert.NotNull(file);
        Assert.Equal(name, file.Name);
        Assert.Equal(size, file.Content.Length);
        Assert.Equal(ContentTypes.FromFileName(name), file.ContentType);
    }

    [Theory]
    [InlineData("{\"type\":\"attach\",\"name\":\"a.txt\",\"data\":\"not base64!\"}")]
    [InlineData("{\"type\":\"attach\",\"name\":\"a.txt\"}")]
    public void Invalid_file_from_the_editor_page_is_ignored(string json) =>
        Assert.Null(EditorMessage.Parse(json).ToAttachment("pasted"));
}

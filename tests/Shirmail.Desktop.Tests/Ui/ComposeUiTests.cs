// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using MimeKit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

public sealed class ComposeUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(AppTheme theme = AppTheme.Light)
    {
        var harness = new UiHarness(theme: theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void New_message_is_sent_through_smtp(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        Assert.True(UiHarness.Find<Button>(window, "ComposeButton").IsEffectivelyEnabled);

        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        compose.To = "Ada <ada@example.org>";
        compose.Subject = "Bonjour";
        compose.Body = "Un message de test.";
        harness.Files.ToPick.Add(new PickedFile("plan.pdf", "application/pdf", [1, 2, 3]));
        UiHarness.Run(() => compose.AttachCommand.ExecuteAsync(null));
        UiHarness.Capture(Assert.Single(window.ChildWindows), $"compose-new-{theme.ToString().ToLowerInvariant()}");

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));

        Assert.Empty(shell.ComposeWindows);
        var (from, recipients, mime) = Assert.Single(harness.Smtp.Sent);
        Assert.Equal("helene@example.org", from);
        Assert.Equal(["ada@example.org"], recipients);
        var message = MimeMessage.Load(new MemoryStream(mime));
        Assert.Equal("Bonjour", message.Subject);
        Assert.Equal("plan.pdf", message.Attachments.Single().ContentDisposition!.FileName);
        // Said in a notification at the bottom left, with its recipients and subject, not in the list's status line.
        var toast = Assert.IsType<ToastViewModel>(shell.Toast);
        Assert.Equal("Message sent", toast.Title);
        Assert.Equal("To Ada", toast.Message);
        Assert.Equal("Bonjour", toast.Caption);
        Assert.True(toast.ShowsSuccess);
        Assert.Empty(shell.StatusMessage);
        Assert.True(UiHarness.Find<Border>(window, "ToastCard").IsEffectivelyVisible);
        UiHarness.Capture(window, $"compose-sent-toast-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaFact]
    public void Sent_notification_names_the_first_recipients_and_counts_the_others()
    {
        using var harness = new UiHarness("en");
        Assert.Equal("To Ada, bob@example.org", ShellViewModel.SentToText(harness.Localizer, "Ada <ada@example.org>, bob@example.org"));
        Assert.Equal("To Ada, Bob and 1 other", ShellViewModel.SentToText(harness.Localizer, "Ada <ada@example.org>, Bob <bob@example.org>, cy@example.org"));
        Assert.Equal("To Ada, Bob and 2 others", ShellViewModel.SentToText(harness.Localizer, "Ada <ada@example.org>, Bob <bob@example.org>, cy@example.org, di@example.org"));
        Assert.Empty(ShellViewModel.SentToText(harness.Localizer, string.Empty));
    }

    [AvaloniaFact]
    public void Sending_without_a_subject_asks_first_and_cancel_keeps_the_message()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.NewMessageCommand.Execute(null);
        var composeWindow = Assert.Single(shell.ComposeWindows);
        var compose = composeWindow.Compose;
        compose.To = "Ada <ada@example.org>";
        compose.Body = "Un message sans objet.";

        var sending = compose.SendCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => composeWindow.Overlay is not null, "no-subject confirmation");
        var confirm = composeWindow.Overlay!;
        Assert.Equal(harness.Localizer["compose.noSubject.title"], confirm.Title);
        Assert.False(confirm.IsDestructive);
        UiHarness.Capture(Assert.Single(window.ChildWindows), "compose-no-subject");
        confirm.CancelCommand.Execute(null);
        UiHarness.Run(() => sending);
        Assert.Empty(harness.Smtp.Sent);
        Assert.Single(shell.ComposeWindows); // still open, to add a subject

        sending = compose.SendCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => composeWindow.Overlay is not null, "confirmation again");
        composeWindow.Overlay!.ConfirmCommand.Execute(null);
        UiHarness.Run(() => sending);
        Assert.Single(harness.Smtp.Sent);
        Assert.Empty(shell.ComposeWindows);
        window.Close();
    }

    [AvaloniaFact]
    public void Reply_is_prefilled_quoted_and_threaded()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        Assert.True(UiHarness.Find<Button>(window, "ReplyButton").IsVisible);

        UiHarness.Run(() => mailbox.ReplyCommand.ExecuteAsync(null));

        var compose = Assert.Single(shell.ComposeWindows).Compose;
        Assert.Equal("Reply", compose.Title);
        Assert.Equal("Sophie Martin <sophie.martin@example.org>", compose.To);
        Assert.Equal("Re: Devis site internet", compose.Subject);
        Assert.Contains("wrote:", compose.Body, StringComparison.Ordinal);
        Assert.Contains("> Bonjour Hélène,", compose.Body, StringComparison.Ordinal);
        UiHarness.Capture(Assert.Single(window.ChildWindows), "compose-reply");

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        Assert.Single(harness.Smtp.Sent);
        window.Close();
    }

    [AvaloniaFact]
    public void Forward_brings_the_attachments()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");

        UiHarness.Run(() => mailbox.ForwardCommand.ExecuteAsync(null));

        var compose = Assert.Single(shell.ComposeWindows).Compose;
        Assert.Equal("Fwd: Devis site internet", compose.Subject);
        Assert.Equal(["Cahier_des_charges.pdf", "Exemple_site.jpg"], compose.Attachments.Select(a => a.FileName));
        Assert.Contains("Forwarded message", compose.Body, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Closing_saves_a_draft_that_appears_in_the_outbox_and_can_be_edited()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        compose.Subject = "Unfinished";
        compose.Body = "To be continued";

        UiHarness.Run(() => compose.CloseCommand.ExecuteAsync(null));

        Assert.Empty(shell.ComposeWindows);
        var mailbox = shell.Mailbox!;
        UiHarness.WaitUntil(() => mailbox.Unsent.HasItems, "draft listed");
        Assert.Equal("1", UiHarness.Find<TextBlock>(window, "UnsentCount").Text);
        Assert.True(UiHarness.Find<Button>(window, "UnsentNavButton").IsVisible);

        UiHarness.Run(() => mailbox.OpenUnsentCommand.ExecuteAsync(null));
        Assert.True(mailbox.ShowUnsent);
        var item = Assert.Single(mailbox.Unsent.Items);
        Assert.Equal(UnsentKind.Draft, item.Kind);
        UiHarness.Capture(window, "outbox-draft");

        // Refreshed after each synchronization: the row stays the same (its selection and focus with it).
        UiHarness.Run(() => mailbox.Unsent.RefreshAsync(CancellationToken.None));
        Assert.Same(item, Assert.Single(mailbox.Unsent.Items));

        mailbox.Unsent.EditCommand.Execute(item);
        var reopened = Assert.Single(shell.ComposeWindows).Compose;
        Assert.Equal("Unfinished", reopened.Subject);
        window.Close();
    }

    [AvaloniaFact]
    public void Discarding_a_written_draft_asks_first()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        compose.Body = "Important text";

        var host = Assert.Single(shell.ComposeWindows);
        var pending = compose.DiscardCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => host.Overlay is not null, "confirmation in the editor window");
        Assert.False(shell.HasOverlay); // the mailbox stays usable
        host.Overlay!.CancelCommand.Execute(null);
        UiHarness.Run(() => pending);
        Assert.Same(host, Assert.Single(shell.ComposeWindows)); // back to the editor, nothing lost
        Assert.Equal("Important text", compose.Body);
        window.Close();
    }

    [AvaloniaFact]
    public void Invalid_recipients_are_shown_and_nothing_is_sent()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        compose.To = "ada@example.org, oops";
        compose.Subject = "Test";

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));

        Assert.Equal(["Invalid address: oops"], compose.Errors);
        Assert.Empty(harness.Smtp.Sent);
        Assert.Same(compose, Assert.Single(shell.ComposeWindows).Compose);
        UiHarness.Capture(Assert.Single(window.ChildWindows), "compose-invalid-recipient");
        window.Close();
    }

    [AvaloniaFact]
    public void Uncertain_delivery_waits_in_the_outbox_and_resending_requires_consent()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.Smtp.Next = new SendOutcome(SendStatus.Uncertain, null, "IOException");
        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        compose.To = "ada@example.org";
        compose.Subject = "Maybe sent";
        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));

        var mailbox = shell.Mailbox!;
        UiHarness.WaitUntil(() => mailbox.Unsent.NeedsAttention, "uncertain item listed");
        var item = mailbox.Unsent.Items.Single();
        Assert.Equal(UnsentKind.Uncertain, item.Kind);
        var toast = Assert.IsType<ToastViewModel>(shell.Toast);
        Assert.Equal("Message waiting in the Outbox", toast.Title);
        Assert.Equal("The message is in the Outbox and will be sent as soon as possible.", toast.Message);
        Assert.Equal("Maybe sent", toast.Caption);
        Assert.False(toast.IsSuccess);

        UiHarness.Run(() => mailbox.OpenUnsentCommand.ExecuteAsync(null));
        UiHarness.Capture(window, "outbox-uncertain");
        harness.Smtp.Next = new SendOutcome(SendStatus.Sent);
        var retry = mailbox.Unsent.RetryCommand.ExecuteAsync(item);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "duplicate warning");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => retry);

        Assert.Single(harness.Smtp.Sent);
        Assert.False(mailbox.Unsent.HasItems);
        window.Close();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// The populated mailbox, rendered at the reference size with data mirroring the mock-up,
/// through the real use cases and SQLite cache.
/// </summary>
public sealed class MailboxScreenshotTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "en")]
    [InlineData(AppTheme.Light, "fr")]
    public void Mailbox_matches_the_reference_layout(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        var mailbox = shell.Mailbox!;
        Assert.Equal(12, mailbox.Messages.Count);
        Assert.Equal("Sophie Martin", mailbox.Messages[0].Sender);
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.SystemFolders[0].BadgeText == "11"
            && UiHarness.Find<TextBlock>(window, "UnreadText").Text?.StartsWith("11", StringComparison.Ordinal) == true, "message body loaded and marked read");

        var frame = UiHarness.Capture(window, $"mailbox-{theme.ToString().ToLowerInvariant()}-{language}");

        // Structure of the mock-up.
        Assert.Equal(language == "fr" ? "Boîte de réception" : "Inbox", mailbox.Title);
        // Opening the selected message marked it read: 12 unread became 11.
        Assert.Equal(language == "fr" ? "11 messages non lus" : "11 unread messages", UiHarness.Find<TextBlock>(window, "UnreadText").Text);
        Assert.Equal(6, mailbox.SystemFolders.Count);
        Assert.Equal("11", mailbox.SystemFolders[0].BadgeText);
        Assert.Equal("3", mailbox.SystemFolders.Single(f => f.Folder.Role == Domain.Mail.SpecialFolder.Drafts).BadgeText);
        Assert.Equal(["A classer", "Clients", "Factures", "Personnel", "Projets"], mailbox.UserFolders.Select(f => f.Name));
        Assert.StartsWith("10:24", mailbox.Messages[0].TimeText, StringComparison.Ordinal); // "10:24", or "10:24 AM" with ICU spacing
        Assert.Equal(language == "fr" ? "Hier" : "Yesterday", mailbox.Messages.Single(m => m.Sender == "Anne Dupont").TimeText);
        Assert.True(mailbox.Messages.Single(m => m.Sender == "Studio Horizon").IsFlagged);
        Assert.Equal("Devis site internet", UiHarness.Find<TextBlock>(window, "ReadingSubject").Text);
        Assert.StartsWith("Bonjour Hélène,", UiHarness.Find<SelectableTextBlock>(window, "ReadingBody").Text, StringComparison.Ordinal);
        Assert.Equal(language == "fr" ? "2 pièces jointes" : "2 attachments", UiHarness.Find<TextBlock>(window, "AttachmentsTitle").Text);
        Assert.Equal(language == "fr" ? "1 sur 12" : "1 of 12", UiHarness.Find<TextBlock>(window, "PositionText").Text);

        // Colours (Ardoise): dark window bar, selected row highlighted with the gradient accent bar.
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Header"), UiHarness.PixelIn(frame, window, UiHarness.Find<Border>(window, "Header"), 0.003, 0.06), where: "header");
        var selectedRow = (Control)UiHarness.Find<ListBox>(window, "MessageList").ContainerFromIndex(0)!;
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Selection"), UiHarness.PixelIn(frame, window, selectedRow, 0.5, 0.05), tolerance: 10, where: "selected row");
        UiHarness.AssertColorNear(UiHarness.GradientMiddle("Brush.Accent.Gradient"), UiHarness.PixelIn(frame, window, selectedRow, 0.003, 0.5), tolerance: 16, where: "selection accent bar");
        UiHarness.AssertColorNear(UiHarness.ResourceColor("Brush.Surface.Card"), UiHarness.PixelIn(frame, window, UiHarness.Find<Border>(window, "ReadingPane"), 0.97, 0.97), where: "reading card");

        window.Close();
        harness.Appearance.Apply(new UserPreferences());
    }

    [AvaloniaFact]
    public void Previous_and_next_buttons_walk_through_the_list()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        mailbox.SelectNextCommand.Execute(null);
        Assert.Same(mailbox.Messages[0], mailbox.SelectedMessage);
        mailbox.SelectNextCommand.Execute(null);
        Assert.Same(mailbox.Messages[1], mailbox.SelectedMessage);
        mailbox.SelectPreviousCommand.Execute(null);
        Assert.Same(mailbox.Messages[0], mailbox.SelectedMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void Selecting_a_folder_shows_its_messages_and_empty_state()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        mailbox.SelectedFolder = mailbox.UserFolders.Single(f => f.Name == "Clients");
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Empty(mailbox.Messages);
        Assert.True(UiHarness.Find<TextBlock>(window, "EmptyFolderText").IsVisible);
        Assert.Equal("Clients", UiHarness.Find<TextBlock>(window, "ListTitle").Text);
        UiHarness.Capture(window, "mailbox-empty-folder");
        window.Close();
    }

    [AvaloniaFact]
    public void Offline_server_keeps_cached_mail_and_shows_a_non_blocking_banner()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        harness.Server.FailWith = ProbeOutcome.Unreachable;
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        Assert.Equal(SyncIndicator.Offline, shell.Sync);
        Assert.Equal(12, shell.Mailbox!.Messages.Count);
        Assert.True(UiHarness.Find<Border>(window, "StatusBanner").IsVisible);
        Assert.Contains("offline", UiHarness.Find<TextBlock>(window, "StatusMessageText").Text, StringComparison.OrdinalIgnoreCase);
        UiHarness.Capture(window, "mailbox-offline");
        window.Close();
    }

    [AvaloniaFact]
    public void Adding_an_account_with_an_untrusted_certificate_requires_an_explicit_decision()
    {
        var certificate = new ServerCertificateInfo("CN=mail.example.org", "CN=mail.example.org", Now.AddDays(-1), Now.AddYears(1), new string('A', 64));
        using var harness = new UiHarness(probe: new ScriptedProbe(ProbeOutcome.CertificateRejected, ProbeOutcome.Success, certificate));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        dialog.ToggleSettingsCommand.Execute(null);
        dialog.DisplayName = "Hélène";
        dialog.EmailAddress = "helene@example.org";
        dialog.UserName = "helene";
        dialog.Password = "pw";
        dialog.IncomingHost = "mail.example.org";
        dialog.OutgoingHost = "mail.example.org";

        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        Assert.Equal(ConnectionTestState.Failed, dialog.State);
        var prompt = Assert.Single(dialog.CertificatePrompts);
        Assert.StartsWith("AA:AA:", prompt.Fingerprint, StringComparison.Ordinal);
        Assert.Null(shell.Mailbox);
        UiHarness.Capture(window, "add-account-certificate-prompt");

        prompt.IsTrusted = true;
        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.Mailbox is not null && !shell.HasOverlay, "account added and dialog closed");

        Assert.Equal("helene@example.org", shell.Mailbox!.Account.EmailAddress);
        Assert.Equal(certificate.Sha256Fingerprint, shell.Mailbox.Account.Incoming.PinnedCertificateSha256);
        Assert.Null(shell.Mailbox.Account.Outgoing.PinnedCertificateSha256);
        UiHarness.WaitUntil(() => shell.Mailbox.Messages.Count == 12, "first synchronization");
        UiHarness.Capture(window, "account-added-mailbox");
        window.Close();
    }

    [AvaloniaFact]
    public void Locked_password_store_prevents_adding_the_account()
    {
        using var harness = new UiHarness();
        harness.Vault.Unavailable = true;
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        dialog.ToggleSettingsCommand.Execute(null);
        dialog.EmailAddress = "helene@example.org";
        dialog.UserName = "helene";
        dialog.Password = "pw";
        dialog.IncomingHost = "imap.example.org";
        dialog.OutgoingHost = "smtp.example.org";

        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));

        Assert.Equal(ConnectionTestState.Failed, dialog.State);
        Assert.Contains("password store", dialog.StatusText, StringComparison.Ordinal);
        Assert.Null(shell.Mailbox);
        window.Close();
    }

    private static DateTimeOffset Now => UiHarness.Now;
}

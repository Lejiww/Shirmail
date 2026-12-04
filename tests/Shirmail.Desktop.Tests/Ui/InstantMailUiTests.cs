// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>New mail shows up as soon as the server announces it (IMAP IDLE), without waiting for the next poll.</summary>
public sealed class InstantMailUiTests
{
    [AvaloniaFact]
    public void A_message_announced_by_the_server_appears_at_once()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var before = mailbox.Messages.Count;
        UiHarness.WaitUntil(() => harness.Server.Watching > 0, "INBOX watched");

        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Rendez-vous demain", "À demain 10 h.", UiHarness.Now.AddMinutes(1));
        harness.Server.AnnounceInboxChange();

        UiHarness.WaitUntil(() => mailbox.Messages.Count == before + 1, "new message listed");
        Assert.Equal("Paul Martin", mailbox.Messages[0].Sender);
        Assert.True(mailbox.Messages[0].IsUnread);
        UiHarness.WaitUntil(() => harness.Server.Watching > 0, "watching again");
        window.Close();
    }

    [AvaloniaFact]
    public void A_folder_opened_for_the_first_time_is_downloaded_at_once()
    {
        using var harness = new UiHarness();
        harness.Server["Spam"].Add("Promo", "promo@example.net", "Gagnez un voyage", "Cliquez ici.", UiHarness.Now.AddDays(-1), seen: true);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        mailbox.SelectedFolder = mailbox.SystemFolders.Single(f => f.Folder.Role == Shirmail.Domain.Mail.SpecialFolder.Junk);

        UiHarness.WaitUntil(() => mailbox.Messages.Count == 1, "spam folder downloaded without waiting for the next pass");
        Assert.Equal("Promo", mailbox.Messages[0].Sender);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_idle_support_the_application_keeps_polling()
    {
        using var harness = new UiHarness();
        harness.Server.SupportsIdle = false;
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        UiHarness.Pump();
        Assert.Equal(0, harness.Server.Watching);
        Assert.True(shell.SyncNowCommand.CanExecute(null));
        window.Close();
    }
}

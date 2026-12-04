// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The interface stays responsive: synchronizing and downloading never run on the UI thread.</summary>
public sealed class ThreadingUiTests
{
    [AvaloniaFact]
    public void Synchronizing_and_opening_messages_run_off_the_ui_thread()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        foreach (var message in mailbox.Messages.Take(4).ToList())
        {
            mailbox.SelectedMessage = message;
            UiHarness.WaitUntil(() => mailbox.Reading.Content is { } content && content.Key == message.Key, "message shown");
        }

        harness.Server["INBOX"].Add("Newcomer", "new@example.org", "Fresh news", "Hello.", UiHarness.Now);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Equal("Fresh news", mailbox.Messages[0].Subject);

        Assert.Equal(0, harness.Server.ServerCallsOnUiThread);
        Assert.False(mailbox.IsEmpty);
        Assert.False(UiHarness.Find<Avalonia.Controls.TextBlock>(window, "EmptyFolderText").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Opening_a_folder_downloads_its_messages_not_cached_yet_in_the_background()
    {
        using var harness = new UiHarness();
        var clients = harness.Server["Clients"];
        for (var i = 0; i < 6; i++)
        {
            clients.Add($"Client {i}", $"client{i}@example.org", $"Order {i}", $"Order body {i}.", UiHarness.Now.AddHours(-i), seen: true);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        mailbox.SelectedFolder = mailbox.UserFolders.First(f => f.Folder.Path == "Clients");
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 6, "folder synchronized");
        var account = mailbox.Account.Id;
        UiHarness.WaitUntil(() => shell.FolderPrefetch(account) is not null, "folder download ahead started");
        UiHarness.Run(() => shell.FolderPrefetch(account)!);
        Assert.Equal(6, harness.Server.ContentFetches("Clients").Count);

        // Opening one of them now needs nothing from the server, and nothing is downloaded twice.
        mailbox.SelectedMessage = mailbox.Messages[3];
        UiHarness.WaitUntil(() => mailbox.Reading.Content?.Key == mailbox.Messages[3].Key, "message shown");
        UiHarness.Run(() => mailbox.LoadFirstPageAsync(CancellationToken.None));
        UiHarness.Pump();
        Assert.All(harness.Server.ContentFetches("Clients"), count => Assert.Equal(1, count));

        // INBOX has a single download ahead, after the synchronization: none of its messages twice.
        if (shell.InboxPrefetch(account) is { } inbox)
        {
            UiHarness.Run(() => inbox);
        }

        Assert.NotEmpty(harness.Server.ContentFetches("INBOX"));
        Assert.All(harness.Server.ContentFetches("INBOX"), count => Assert.Equal(1, count));
        window.Close();
    }
}

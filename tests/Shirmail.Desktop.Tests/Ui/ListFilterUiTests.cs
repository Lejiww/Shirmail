// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The "All" and "Unread" chips above the mail list.</summary>
public sealed class ListFilterUiTests
{
    [AvaloniaFact]
    public void The_unread_chip_lists_unread_mail_only_and_keeps_what_is_read_meanwhile()
    {
        using var harness = new UiHarness();
        var clients = harness.Server["Clients"];
        for (var i = 0; i < 5; i++)
        {
            clients.Add($"Client {i}", $"client{i}@example.org", $"Order {i}", $"Order body {i}.", UiHarness.Now.AddHours(-i), seen: i % 2 == 1);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedFolder = mailbox.UserFolders.First(f => f.Folder.Path == "Clients");
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 5, "folder synchronized");

        var all = UiHarness.Find<Button>(window, "FilterAllChip");
        var unread = UiHarness.Find<Button>(window, "FilterUnreadChip");
        Assert.True(all.IsVisible);
        Assert.Contains("active", all.Classes);
        Assert.DoesNotContain("active", unread.Classes);

        unread.Command!.Execute(null);
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 3, "unread messages only");
        Assert.Equal(["Order 0", "Order 2", "Order 4"], mailbox.Messages.Select(m => m.Subject));
        Assert.Contains("active", unread.Classes);
        Assert.DoesNotContain("active", all.Classes);

        // Reading a message under the filter does not pull it from under the cursor, even after a refresh.
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => !mailbox.Messages[0].IsUnread, "message read");

        // The row is read at once, the cache and the queue follow in the background: the refresh starts once the
        // server has it, else a pass reading the server first may show it unread until the next one.
        var opened = clients.Messages.Values.Single(m => m.Message.Subject == "Order 0").Message.Uid;
        UiHarness.WaitUntil(() => clients.Messages[opened].Message.Flags.HasFlag(Shirmail.Domain.Mail.MessageMarks.Seen), "read on the server");
        harness.WaitForServer();
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Equal(["Order 0", "Order 2", "Order 4"], mailbox.Messages.Select(m => m.Subject));

        // Opening the filter again lists what is still unread.
        all.Command!.Execute(null);
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 5, "every message");
        unread.Command!.Execute(null);
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 2, "unread messages only, again");
        window.Close();
    }

    [AvaloniaFact]
    public void A_folder_without_unread_mail_says_so_under_the_unread_chip()
    {
        using var harness = new UiHarness();
        harness.Server["Clients"].Add("Client", "client@example.org", "Order", "Order body.", UiHarness.Now, seen: true);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedFolder = mailbox.UserFolders.First(f => f.Folder.Path == "Clients");
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 1, "folder synchronized");

        mailbox.ShowUnreadCommand.Execute(null);
        UiHarness.WaitUntil(() => mailbox.IsEmpty, "empty list");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<TextBlock>(window, "EmptyUnreadText").IsVisible);
        Assert.False(UiHarness.Find<TextBlock>(window, "EmptyFolderText").IsVisible);
        window.Close();
    }
}

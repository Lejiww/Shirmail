// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Every action shows at once; the server follows in the background, and a refusal is undone and said.</summary>
public sealed class OptimisticActionsUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open()
    {
        var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaFact]
    public void Actions_show_at_once_while_the_server_is_slow()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        harness.Server.WriteDelay = TimeSpan.FromSeconds(3);
        var count = mailbox.Messages.Count;
        var starred = mailbox.Messages[1];
        var clock = Stopwatch.StartNew();

        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.Run(() => mailbox.SpamCommand.ExecuteAsync(null));

        // The next row is now selected, which reads it in the background: that change must reach the cache
        // first, so that it never meets the actions below (a read finding the row already read by "mark all"
        // counts as not applied and puts the row back as it was before the star).
        Assert.Same(starred, mailbox.SelectedMessage);
        UiHarness.WaitUntil(
            () => UiHarness.Run(() => harness.MailStore.GetMessagesAsync([starred.Key], CancellationToken.None)).Single().Flags.HasFlag(MessageMarks.Seen),
            "the opened row read in the cache");
        UiHarness.Run(() => mailbox.ToggleStarCommand.ExecuteAsync(starred));
        UiHarness.Run(() => mailbox.MarkAllReadCommand.ExecuteAsync(null));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"the interface waited for the server ({clock.Elapsed})");
        Assert.Equal(count - 1, mailbox.Messages.Count);
        Assert.True(starred.IsFlagged);
        Assert.All(mailbox.Messages, m => Assert.False(m.IsUnread));

        harness.WaitForServer();
        Assert.True(harness.Server["INBOX"].Messages.Values.Single(m => m.Message.Subject == starred.Subject).Message.Flags.HasFlag(MessageMarks.Flagged));
        window.Close();
    }

    [AvaloniaFact]
    public void A_permanent_delete_leaves_the_list_as_soon_as_it_is_confirmed()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));
        mailbox.SelectedFolder = mailbox.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Trash);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        mailbox.SelectedMessage = mailbox.Messages.Single();
        harness.Server.WriteDelay = TimeSpan.FromSeconds(3);

        var pending = mailbox.DeleteCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation dialog");
        var clock = Stopwatch.StartNew();
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"the deletion waited for the server ({clock.Elapsed})");
        Assert.Empty(mailbox.Messages);
        Assert.Single(harness.Server["Trash"].Messages); // the server has not answered yet
        harness.WaitForServer();
        Assert.Empty(harness.Server["Trash"].Messages);
        window.Close();
    }

    [AvaloniaFact]
    public void A_change_the_server_refuses_comes_back_and_is_said()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var count = mailbox.Messages.Count;
        var subject = mailbox.Messages[0].Subject;
        var wasUnread = mailbox.Messages[0].IsUnread;
        harness.Server.RefuseWrites = true;

        // Opening it marks it read: refused, it is unread again. The read is queued in the background, so the
        // refusal itself is waited for (the row alone may already look unread, and the queue may still be empty);
        // otherwise it is sent, and said, together with the next change.
        var rejected = harness.Localizer.Plural("action.rejected", 1);
        mailbox.SelectedMessage = mailbox.Messages[0];
        if (wasUnread)
        {
            UiHarness.WaitUntil(() => shell.StatusMessage == rejected, "read mark refused");
        }

        harness.WaitForServer();
        UiHarness.WaitUntil(() => mailbox.Messages[0].IsUnread == wasUnread, "read mark undone");
        shell.StatusMessage = string.Empty;

        // Moving it to Spam: off the list at once, back when the server refuses (after a while here).
        harness.Server.WriteDelay = TimeSpan.FromMilliseconds(500);
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.Run(() => mailbox.SpamCommand.ExecuteAsync(null));
        Assert.Equal(count - 1, mailbox.Messages.Count);

        harness.WaitForServer();
        UiHarness.WaitUntil(() => mailbox.Messages.Count == count, "message back in the list");
        Assert.Equal(wasUnread, mailbox.Messages.Single(m => m.Subject == subject).IsUnread);
        UiHarness.WaitUntil(() => shell.StatusMessage == rejected, "refusal said");
        Assert.Empty(harness.Server["Spam"].Messages);
        window.Close();
    }
}

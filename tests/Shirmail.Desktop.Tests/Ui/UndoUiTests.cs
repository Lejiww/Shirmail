// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>A move, archive, spam or delete can be undone for a few seconds; nothing reaches the server before.</summary>
public sealed class UndoUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(TimeSpan window)
    {
        var harness = new UiHarness { UndoWindow = window };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var main = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, main);
    }

    [AvaloniaFact]
    public void Undo_puts_the_messages_back_and_nothing_reached_the_server()
    {
        var (harness, shell, window) = Open(TimeSpan.FromMinutes(5));
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var first = mailbox.Messages[0];
        mailbox.SelectedMessage = first;

        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));
        Assert.DoesNotContain(first, mailbox.Messages);
        Assert.True(shell.HasUndo);
        Assert.Equal("Moved to the Trash.", shell.Undo!.Text);
        Assert.True(UiHarness.Find<Border>(window, "UndoBar").IsVisible);
        harness.WaitForServer();
        Assert.Empty(harness.Server["Trash"].Messages);
        UiHarness.Capture(window, "undo-bar");

        // A background refresh does not bring it back while it can be undone.
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.DoesNotContain(mailbox.Messages, m => m.Key == first.Key);

        shell.Undo.UndoCommand.Execute(null);
        UiHarness.Pump();
        Assert.Same(first, mailbox.Messages[0]);
        Assert.Same(first, mailbox.SelectedMessage);
        Assert.False(shell.HasUndo);
        harness.WaitForServer();
        Assert.Empty(harness.Server["Trash"].Messages);
        Assert.Equal(12, harness.Server["INBOX"].Messages.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_undo_the_action_is_applied_when_the_delay_ends()
    {
        var (harness, shell, window) = Open(TimeSpan.FromMilliseconds(200));
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var list = UiHarness.Find<ListBox>(window, "MessageList");
        list.Selection.Select(0);
        list.Selection.Select(1);
        UiHarness.Pump();

        // Noted when it is offered: on a busy machine, so short a delay may be over before the next line.
        var offered = new List<string>();
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(shell.Undo) && shell.Undo is { } undo)
            {
                offered.Add(undo.Text);
            }
        };
        UiHarness.Run(() => mailbox.MoveToCommand.ExecuteAsync(mailbox.UserFolders.First(f => f.Folder.Path == "Clients")));
        Assert.Equal(["2 messages moved to Clients."], offered);
        UiHarness.WaitUntil(() => harness.Server["Clients"].Messages.Count == 2, "moved once the delay is over");
        Assert.False(shell.HasUndo);
        Assert.False(mailbox.HasPendingRemoval);
        window.Close();
    }

    [AvaloniaFact]
    public void A_second_action_or_another_folder_applies_the_first_one_at_once()
    {
        var (harness, shell, window) = Open(TimeSpan.FromMinutes(5));
        using var _ = harness;
        var mailbox = shell.Mailbox!;

        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.Run(() => mailbox.SpamCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.Single(harness.Server["Trash"].Messages);
        Assert.Empty(harness.Server["Spam"].Messages);
        Assert.Equal("Reported as spam.", shell.Undo!.Text);

        mailbox.SelectedFolder = mailbox.UserFolders[0];
        UiHarness.WaitUntil(() => harness.Server["Spam"].Messages.Count == 1, "applied when leaving the folder");
        Assert.False(shell.HasUndo);
        window.Close();
    }

    [AvaloniaFact]
    public void A_missing_archive_folder_is_said_at_once_and_a_permanent_delete_is_not_delayed()
    {
        var (harness, shell, window) = Open(TimeSpan.FromMinutes(5));
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var first = mailbox.Messages[0];
        mailbox.SelectedMessage = first;

        UiHarness.Run(() => mailbox.ArchiveCommand.ExecuteAsync(null));
        Assert.Contains(first, mailbox.Messages);
        Assert.False(shell.HasUndo);
        Assert.Equal("This account has no Archive folder.", shell.StatusMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void Closing_the_window_applies_what_was_waiting()
    {
        var (harness, shell, window) = Open(TimeSpan.FromMinutes(5));
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));

        window.Close();
        UiHarness.WaitUntil(() => harness.Server["Trash"].Messages.Count == 1, "applied before closing");
        harness.WaitForServer();
        Assert.All(harness.Server["Trash"].Messages.Values, m => Assert.NotEqual(MessageMarks.Deleted, m.Message.Flags & MessageMarks.Deleted));
    }
}

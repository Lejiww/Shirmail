// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

public sealed class MessageActionsUiTests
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
    public void Opening_a_message_marks_it_read_and_updates_the_badge()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var first = mailbox.Messages[0];
        Assert.True(first.IsUnread);

        mailbox.SelectedMessage = first;
        UiHarness.WaitUntil(() => !first.IsUnread && mailbox.SystemFolders[0].BadgeText == "11", "read and counter updated");

        harness.WaitForServer();
        Assert.True(harness.Server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Devis site internet").Message.Flags.HasFlag(MessageMarks.Seen));
        Assert.Equal("11 unread messages", UiHarness.Find<TextBlock>(window, "UnreadText").Text);
        UiHarness.Capture(window, "reading-toolbar");
        window.Close();
    }

    [AvaloniaFact]
    public void Star_button_in_the_list_toggles_the_flag()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var item = shell.Mailbox!.Messages.Single(m => m.Sender == "Contact Pro");

        UiHarness.Run(() => shell.Mailbox.ToggleStarCommand.ExecuteAsync(item));

        Assert.True(item.IsFlagged);
        harness.WaitForServer();
        Assert.True(harness.Server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Demande d'informations").Message.Flags.HasFlag(MessageMarks.Flagged));
        window.Close();
    }

    [AvaloniaFact]
    public void Delete_moves_to_trash_and_selects_the_next_message()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        var next = mailbox.Messages[1];

        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));

        Assert.Equal(11, mailbox.Messages.Count);
        Assert.Same(next, mailbox.SelectedMessage);
        harness.WaitForServer();
        Assert.Single(harness.Server["Trash"].Messages);
        Assert.False(shell.HasOverlay); // moving to Trash needs no confirmation
        window.Close();
    }

    [AvaloniaFact]
    public void Deleting_from_trash_asks_for_confirmation_and_cancel_keeps_the_message()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));
        mailbox.SelectedFolder = mailbox.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Trash);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        mailbox.SelectedMessage = mailbox.Messages.Single();

        var pending = mailbox.DeleteCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation dialog");
        UiHarness.Capture(window, "confirm-permanent-delete");
        var confirm = (ConfirmViewModel)shell.Overlay!;
        Assert.True(confirm.IsDestructive);
        confirm.CancelCommand.Execute(null);
        UiHarness.Run(() => pending);
        harness.WaitForServer();
        Assert.Single(harness.Server["Trash"].Messages);
        Assert.Single(mailbox.Messages);

        pending = mailbox.DeleteCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation dialog again");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
        harness.WaitForServer();
        Assert.Empty(harness.Server["Trash"].Messages);
        Assert.Empty(mailbox.Messages);
        window.Close();
    }

    [AvaloniaFact]
    public void Missing_archive_folder_is_explained_instead_of_failing_silently()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];

        UiHarness.Run(() => mailbox.ArchiveCommand.ExecuteAsync(null));

        Assert.Equal(12, mailbox.Messages.Count);
        Assert.Equal("This account has no Archive folder.", shell.StatusMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void Offline_actions_are_applied_locally_and_announced()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var item = mailbox.Messages.Single(m => m.Sender == "Newsletter Tech");
        harness.Server.FailWith = ProbeOutcome.Unreachable;

        UiHarness.Run(() => mailbox.ToggleStarCommand.ExecuteAsync(item));

        Assert.True(item.IsFlagged);
        Assert.Contains("offline", shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
        harness.Server.FailWith = null;
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.True(harness.Server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Les nouveautés de la semaine").Message.Flags.HasFlag(MessageMarks.Flagged));
        window.Close();
    }

    [AvaloniaFact]
    public void Move_flyout_lists_other_folders_and_moves_the_message()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        Assert.DoesNotContain(mailbox.MoveTargets, f => f.Folder.Role == SpecialFolder.Inbox);

        UiHarness.Run(() => mailbox.MoveToCommand.ExecuteAsync(mailbox.MoveTargets.Single(f => f.Name == "Clients")));

        Assert.Equal(11, mailbox.Messages.Count);
        harness.WaitForServer();
        Assert.Single(harness.Server["Clients"].Messages);
        window.Close();
    }
}

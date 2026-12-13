// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Domain.Mail;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Emptying the Trash or the Spam folder: counted, confirmed, and never offered elsewhere.</summary>
public sealed class EmptyFolderUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open()
    {
        var harness = new UiHarness();
        for (var i = 0; i < 4; i++)
        {
            harness.Server["Trash"].Add("Deals Daily", "offers@deals.test", $"Old offer {i}", "Buy now.", UiHarness.Now.AddDays(-40 - i), flagged: i == 0);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static void Answer(ShellViewModel shell, Task pending, bool confirm)
    {
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel || pending.IsCompleted, "confirmation");
        if (shell.Overlay is ConfirmViewModel dialog)
        {
            (confirm ? dialog.ConfirmCommand : dialog.CancelCommand).Execute(null);
        }

        UiHarness.Run(() => pending);
    }

    [AvaloniaFact]
    public void The_trash_is_emptied_only_once_confirmed_with_its_count()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var trash = mailbox.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Trash);
        var inboxBefore = harness.Server["INBOX"].Messages.Count;
        var before = harness.Server["Trash"].Messages.Count;
        Assert.True(before >= 4);

        Answer(shell, shell.EmptyFolderCommand.ExecuteAsync(trash), confirm: false);
        Assert.Equal(before, harness.Server["Trash"].Messages.Count);

        var pending = shell.EmptyFolderCommand.ExecuteAsync(trash);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        var dialog = (ConfirmViewModel)shell.Overlay!;
        Assert.True(dialog.IsDestructive);
        Assert.Contains($"{before} messages", dialog.Message, StringComparison.Ordinal);
        Assert.Contains("cannot be undone", dialog.Message, StringComparison.Ordinal);
        UiHarness.Capture(window, "folder-empty-confirm");
        Answer(shell, pending, confirm: true);

        Assert.Empty(harness.Server["Trash"].Messages);
        Assert.Equal(inboxBefore, harness.Server["INBOX"].Messages.Count);
        Assert.Contains($"{before} messages", shell.StatusMessage, StringComparison.Ordinal);

        // The synchronization that follows does not wipe the notice of what was just done.
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Contains($"{before} messages", shell.StatusMessage, StringComparison.Ordinal);

        // Already empty: said, nothing asked.
        UiHarness.Run(() => shell.EmptyFolderCommand.ExecuteAsync(trash));
        Assert.Null(shell.Overlay);
        window.Close();
    }

    [AvaloniaFact]
    public void Only_the_trash_and_the_spam_folder_can_be_emptied()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var folders = mailbox.SystemFolders.Concat(mailbox.UserFolders).ToList();
        Assert.Equal([SpecialFolder.Junk, SpecialFolder.Trash], folders.Where(f => f.CanEmpty).Select(f => f.Folder.Role).Order());

        var inbox = folders.Single(f => f.Folder.Role == SpecialFolder.Inbox);
        var count = harness.Server["INBOX"].Messages.Count;
        UiHarness.Run(() => shell.EmptyFolderCommand.ExecuteAsync(inbox));
        Assert.Null(shell.Overlay);
        Assert.Equal(count, harness.Server["INBOX"].Messages.Count);

        // The use case itself refuses any other folder, whoever calls it.
        var result = UiHarness.Run(() => harness.Cleanup.EmptyAsync(inbox.Folder.AccountId, inbox.Folder.Id, null, CancellationToken.None));
        Assert.Equal(0, result.Done);
        Assert.True(result.MissingFolder);
        Assert.Equal(count, harness.Server["INBOX"].Messages.Count);
        window.Close();
    }
}

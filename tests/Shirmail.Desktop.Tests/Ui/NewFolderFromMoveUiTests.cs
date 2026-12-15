// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Mail;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>"New folder…" where a folder is chosen: moving messages, moving a whole stack, a rule's folder.</summary>
public sealed class NewFolderFromMoveUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open()
    {
        var harness = new UiHarness();
        for (var i = 0; i < 3; i++)
        {
            harness.Server["INBOX"].Add("Power Co", "billing@power.test", $"Invoice {i}", "Amount due.", UiHarness.Now.AddDays(-10 - i));
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    /// <summary>Names the folder in the dialog asked over what was shown, and confirms it.</summary>
    private static void NameNewFolder(ShellViewModel shell, string name)
    {
        UiHarness.WaitUntil(() => shell.Overlay is FolderDialogViewModel, "the new folder dialog");
        var dialog = (FolderDialogViewModel)shell.Overlay!;
        Assert.Equal(FolderDialogMode.Create, dialog.Mode);
        dialog.FolderName = name;
        UiHarness.Run(() => dialog.ConfirmCommand.ExecuteAsync(null));
    }

    [AvaloniaFact]
    public void Messages_are_moved_to_a_folder_created_from_the_move_list()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Subject == "Invoice 0");
        UiHarness.Pump();

        // The Move list ends with "Move to a new folder…", and the message menu offers it too.
        var move = UiHarness.Find<Button>(window, "MoveButton");
        move.Flyout!.ShowAt(move);
        UiHarness.Pump();
        var create = UiHarness.Find<Button>(window, "MoveNewFolder");
        Assert.True(create.IsEffectivelyVisible);
        UiHarness.Capture(window, "move-new-folder");
        move.Flyout.Hide();
        UiHarness.Pump();

        // Refused: nothing moves, the list stays as it was.
        var pending = mailbox.MoveToNewFolderCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is FolderDialogViewModel, "the new folder dialog");
        ((FolderDialogViewModel)shell.Overlay!).CancelCommand.Execute(null);
        UiHarness.Run(() => pending);
        Assert.Null(shell.Overlay);
        Assert.Contains(mailbox.Messages, m => m.Subject == "Invoice 0");

        // Named: the folder is created on the server, listed, and the message goes there.
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Subject == "Invoice 0");
        pending = mailbox.MoveToNewFolderCommand.ExecuteAsync(null);
        NameNewFolder(shell, "Bills");
        UiHarness.Run(() => pending);
        harness.WaitForServer();
        Assert.Contains(mailbox.UserFolders, f => f.Folder.Path == "Bills");
        Assert.Equal("Invoice 0", Assert.Single(harness.Server["Bills"].Messages.Values).Message.Subject);
        Assert.DoesNotContain(mailbox.Messages, m => m.Subject == "Invoice 0");
        window.Close();
    }

    [AvaloniaFact]
    public void A_whole_stack_is_moved_to_a_folder_created_from_its_move_menu()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.ShowStacksCommand.ExecuteAsync(null));
        var page = shell.StacksPage!;
        UiHarness.WaitUntil(() => page.HasLoaded && !page.IsLoading, "stacks grouped");
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "billing@power.test");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        var stack = page.SelectedStack!;

        // The last entry of "Move all to" creates the folder.
        var create = stack.MoveMenu[^1];
        Assert.Equal("New folder…", create.Header);
        Assert.Empty(create.Children);
        create.Move!.Execute(null);
        NameNewFolder(shell, "Power");
        UiHarness.WaitUntil(() => shell.StatusMessage == "3 messages moved to Power. The server is up to date.", "the stack moved");
        harness.WaitForServer();
        Assert.Equal(3, harness.Server["Power"].Messages.Count);
        Assert.True(shell.IsStacksShown, "the page stays shown");
        window.Close();
    }

    [AvaloniaFact]
    public void A_rule_moves_mail_to_a_folder_created_from_its_editor_and_the_editor_comes_back()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.From?.Address == "billing@power.test");
        UiHarness.Run(() => shell.CreateRuleFromMessageCommand.ExecuteAsync(null));
        var page = Assert.IsType<RulesViewModel>(shell.Overlay);
        var step = Assert.Single(page.Steps);
        Assert.Equal(RuleAction.Move, step.Action.Value);
        Assert.True(step.CanCreateFolder);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Button>(window, "StepNewFolder").IsEffectivelyVisible);

        // The dialog is asked over the editor, which comes back with the new folder chosen.
        var pending = step.NewFolderCommand.ExecuteAsync(null);
        NameNewFolder(shell, "Energy");
        UiHarness.Run(() => pending);
        Assert.Same(page, shell.Overlay);
        Assert.Equal("Energy", step.Folder?.Label);
        Assert.Contains(step.Folders, f => f.Label == "Energy");
        UiHarness.Pump();
        UiHarness.Capture(window, "rules-new-folder");

        UiHarness.Run(() => page.SaveCommand.ExecuteAsync(null));
        Assert.Contains("Energy", Assert.Single(page.Items).Summary, StringComparison.Ordinal);
        Assert.True(harness.Server["Energy"] is not null);
        window.Close();
    }
}

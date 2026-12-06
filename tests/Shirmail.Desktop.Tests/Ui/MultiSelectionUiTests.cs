// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Several messages selected in the list: every action applies to all of them, in one request per account.</summary>
public sealed class MultiSelectionUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window, ListBox List) Open(string language = "en")
    {
        var harness = new UiHarness(language);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window, UiHarness.Find<ListBox>(window, "MessageList"));
    }

    private static void Select(ListBox list, params int[] indexes)
    {
        list.Selection.Clear();
        foreach (var index in indexes)
        {
            list.Selection.Select(index);
        }

        UiHarness.Pump();
    }

    [AvaloniaTheory]
    [InlineData("en", "3 messages selected")]
    [InlineData("fr", "3 messages sélectionnés")]
    public void Selecting_several_messages_shows_the_selection_and_its_actions(string language, string text)
    {
        var (harness, shell, window, list) = Open(language);
        using var _ = harness;
        var mailbox = shell.Mailbox!;

        Select(list, 1, 2, 4);

        Assert.Equal(3, mailbox.SelectedMessages.Count);
        Assert.True(mailbox.HasMultipleSelection);
        Assert.True(UiHarness.Find<StackPanel>(window, "SelectionPanel").IsVisible);
        Assert.False(UiHarness.Find<Panel>(window, "SingleMessage").IsVisible);
        Assert.Equal(text, UiHarness.Find<TextBlock>(window, "SelectionCountText").Text);
        UiHarness.Capture(window, $"multi-selection-{language}");

        // Back to one message: it is shown again.
        Select(list, 2);
        Assert.False(mailbox.HasMultipleSelection);
        Assert.True(UiHarness.Find<Panel>(window, "SingleMessage").IsVisible);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(Application.Preferences.AppTheme.Light)]
    [InlineData(Application.Preferences.AppTheme.Dark)]
    public void Clicking_the_round_avatar_of_rows_ticks_them_with_the_mouse_alone(Application.Preferences.AppTheme theme)
    {
        var harness = new UiHarness(theme: theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var list = UiHarness.Find<ListBox>(window, "MessageList");
        Select(list, 0);

        Button CheckOf(int index) => list.GetVisualDescendantsOfType<Button>()
            .First(b => b.Name == "RowCheck" && ReferenceEquals(b.DataContext, mailbox.Messages[index]));

        // A real click on the avatar of the second and third rows: they join the first instead of replacing it.
        foreach (var index in new[] { 1, 2 })
        {
            var check = CheckOf(index);
            var point = check.TranslatePoint(new Avalonia.Point(check.Bounds.Width / 2, check.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            UiHarness.Pump();
        }

        Assert.Equal(3, mailbox.SelectedMessages.Count);
        Assert.True(mailbox.HasMultipleSelection);
        Assert.True(UiHarness.Find<StackPanel>(window, "SelectionPanel").IsVisible);

        // Every row shows its circle; the ticked ones are filled.
        Assert.Contains("checking", CheckOf(5).Classes);
        Assert.DoesNotContain("checked", CheckOf(5).Classes);
        Assert.Contains("checked", CheckOf(2).Classes);
        UiHarness.Capture(window, $"multi-selection-ticks-{theme.ToString().ToLowerInvariant()}");

        // Unticking one keeps the others.
        CheckOf(1).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiHarness.Pump();
        Assert.Equal(2, mailbox.SelectedMessages.Count);
        Assert.DoesNotContain(mailbox.Messages[1], mailbox.SelectedMessages);
        window.Close();
    }

    [AvaloniaFact]
    public void Delete_star_and_read_apply_to_the_whole_selection()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var inbox = harness.Server["INBOX"];

        // Read / unread: one unread among them, so all become read; then all unread.
        var picked = new[] { 0, 1, 2 }.Select(i => mailbox.Messages[i]).ToList();
        Select(list, 0, 1, 2);

        // Selecting the first row opened it for an instant, which reads it in the background: that change must
        // reach the server first, so that it cannot be queued after the changes below and undo them there.
        UiHarness.WaitUntil(() => inbox.Messages[picked[0].Summary.Uid].Message.Flags.HasFlag(MessageMarks.Seen), "opened row read on the server");
        harness.WaitForServer();
        UiHarness.Run(() => mailbox.ToggleReadCommand.ExecuteAsync(null));
        Assert.All(picked, m => Assert.False(m.IsUnread));
        UiHarness.Run(() => mailbox.ToggleReadCommand.ExecuteAsync(null));
        Assert.All(picked, m => Assert.True(m.IsUnread));
        harness.WaitForServer();
        Assert.All(picked, m => Assert.False(inbox.Messages[m.Summary.Uid].Message.Flags.HasFlag(MessageMarks.Seen)));

        // Star: the star of a selected row stars the whole selection.
        UiHarness.Run(() => mailbox.ToggleStarCommand.ExecuteAsync(picked[1]));
        Assert.All(picked, m => Assert.True(m.IsFlagged));
        harness.WaitForServer();
        Assert.All(picked, m => Assert.True(inbox.Messages[m.Summary.Uid].Message.Flags.HasFlag(MessageMarks.Flagged)));

        // Delete: all three go to the Trash in one go; the next message is selected.
        var next = mailbox.Messages[3];
        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.Equal(3, harness.Server["Trash"].Messages.Count);
        Assert.DoesNotContain(mailbox.Messages, picked.Contains);
        Assert.Same(next, mailbox.SelectedMessage);
        Assert.False(mailbox.HasMultipleSelection);
        window.Close();
    }

    [AvaloniaFact]
    public void Rows_ticked_with_a_finger_take_the_actions_and_no_message_opens_in_their_place()
    {
        var (harness, shell, window, _) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = null;
        UiHarness.Pump();

        // One row ticked is already a selection: the actions apply to it alone, nothing is opened.
        var first = mailbox.Messages[0];
        mailbox.TogglePickCommand.Execute(first);
        Assert.True(mailbox.IsPicking);
        Assert.True(first.IsPicked);
        Assert.Null(mailbox.SelectedMessage);
        Assert.Equal("1 message selected", mailbox.SelectionText);

        // Two more, then one unticked again.
        var second = mailbox.Messages[1];
        mailbox.TogglePickCommand.Execute(second);
        mailbox.TogglePickCommand.Execute(mailbox.Messages[2]);
        mailbox.TogglePickCommand.Execute(mailbox.Messages[2]);
        Assert.Equal([first, second], mailbox.SelectedMessages);

        var third = mailbox.Messages[2];
        var thirdStarred = third.IsFlagged;
        UiHarness.Run(() => mailbox.ToggleStarCommand.ExecuteAsync(null));
        Assert.True(first.IsFlagged);
        Assert.True(second.IsFlagged);
        Assert.Equal(thirdStarred, third.IsFlagged);
        Assert.True(mailbox.IsPicking);

        // Taken off the list: the ticks are cleared and the list stays shown.
        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.Equal(2, harness.Server["Trash"].Messages.Count);
        Assert.False(mailbox.IsPicking);
        Assert.Null(mailbox.SelectedMessage);
        Assert.DoesNotContain(mailbox.Messages, m => m.IsPicked);

        // Everything ticked, then nothing.
        mailbox.PickAllCommand.Execute(null);
        Assert.Equal(mailbox.Messages.Count, mailbox.SelectedMessages.Count);
        mailbox.StopPickingCommand.Execute(null);
        Assert.False(mailbox.IsPicking);
        Assert.Empty(mailbox.SelectedMessages);
        window.Close();
    }

    [AvaloniaFact]
    public void The_menu_of_a_row_acts_on_that_row_without_opening_it_or_another()
    {
        var (harness, shell, window, _) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = null;
        UiHarness.Pump();

        var row = mailbox.Messages[1];
        mailbox.MenuTarget = row;
        UiHarness.Run(() => mailbox.MoveToCommand.ExecuteAsync(mailbox.UserFolders.First(f => f.Folder.Path == "Clients")));
        harness.WaitForServer();
        Assert.Single(harness.Server["Clients"].Messages);
        Assert.DoesNotContain(row, mailbox.Messages);
        Assert.Null(mailbox.SelectedMessage);

        // Another row touched: the menu's row is forgotten, the actions go back to the message shown.
        var shown = mailbox.Messages[0];
        mailbox.MenuTarget = mailbox.Messages[2];
        mailbox.SelectedMessage = shown;
        Assert.Null(mailbox.MenuTarget);
        window.Close();
    }

    [AvaloniaFact]
    public void Moving_several_messages_and_confirming_a_permanent_delete_of_all_of_them()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;

        Select(list, 0, 1);
        UiHarness.Run(() => mailbox.MoveToCommand.ExecuteAsync(mailbox.UserFolders.First(f => f.Folder.Path == "Clients")));
        harness.WaitForServer();
        Assert.Equal(2, harness.Server["Clients"].Messages.Count);

        Select(list, 0, 1);
        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));
        mailbox.SelectedFolder = mailbox.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Trash);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Equal(2, mailbox.Messages.Count);

        Select(list, 0, 1);
        var pending = mailbox.DeleteCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation dialog");
        var confirm = (ConfirmViewModel)shell.Overlay!;
        Assert.Equal("These 2 messages will be erased from the server and cannot be recovered.", confirm.Message);
        confirm.ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
        harness.WaitForServer();
        Assert.Empty(harness.Server["Trash"].Messages);
        Assert.Empty(mailbox.Messages);
        window.Close();
    }

    [AvaloniaFact]
    public void Mark_all_as_read_reads_the_whole_folder_on_the_server_too()
    {
        var (harness, shell, window, _) = Open();
        using var __ = harness;
        var mailbox = shell.Mailbox!;
        Assert.True(mailbox.SystemFolders[0].Folder.UnreadCount > 0);

        UiHarness.Run(() => mailbox.MarkAllReadCommand.ExecuteAsync(null));

        Assert.All(mailbox.Messages, m => Assert.False(m.IsUnread));
        Assert.Null(mailbox.SystemFolders[0].BadgeText);
        harness.WaitForServer();
        Assert.All(harness.Server["INBOX"].Messages.Values, m => Assert.True(m.Message.Flags.HasFlag(MessageMarks.Seen), m.Message.Subject));
        Assert.Equal("0 unread messages", UiHarness.Find<TextBlock>(window, "UnreadText").Text);
        window.Close();
    }
}

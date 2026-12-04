// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Messages dragged from the list and dropped on a folder are moved there.</summary>
public sealed class DragDropUiTests
{
    private static Point CenterOf(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    [AvaloniaFact]
    public void Dropping_messages_on_a_folder_moves_them_and_the_folder_shows_where_they_go()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var folders = UiHarness.Find<ListBox>(window, "UserFolderList");
        var clients = (ListBoxItem)folders.ContainerFromItem(mailbox.UserFolders.First(f => f.Folder.Path == "Clients"))!;
        var inbox = (ListBoxItem)UiHarness.Find<ListBox>(window, "SystemFolderList").ContainerFromIndex(0)!;
        var dragged = new MessageDrag([mailbox.Messages[1], mailbox.Messages[2]]);

        // Over the folder the messages are in: nothing to do there.
        window.DragDrop(CenterOf(window, inbox), RawDragEventType.DragEnter, dragged.ToDataTransfer(), DragDropEffects.Move, RawInputModifiers.None);
        window.DragDrop(CenterOf(window, inbox), RawDragEventType.DragOver, dragged.ToDataTransfer(), DragDropEffects.Move, RawInputModifiers.None);
        Assert.DoesNotContain("dropTarget", inbox.Classes);

        // Over another folder: highlighted, then the drop moves both messages.
        window.DragDrop(CenterOf(window, clients), RawDragEventType.DragOver, dragged.ToDataTransfer(), DragDropEffects.Move, RawInputModifiers.None);
        Assert.Contains("dropTarget", clients.Classes);
        UiHarness.Capture(window, "drag-over-folder");

        window.DragDrop(CenterOf(window, clients), RawDragEventType.Drop, dragged.ToDataTransfer(), DragDropEffects.Move, RawInputModifiers.None);
        UiHarness.WaitUntil(() => harness.Server["Clients"].Messages.Count == 2, "messages moved on the server");
        Assert.DoesNotContain(dragged.Messages[0], mailbox.Messages);
        Assert.DoesNotContain(dragged.Messages[1], mailbox.Messages);
        Assert.DoesNotContain("dropTarget", clients.Classes);
        window.Close();
    }

    [AvaloniaFact]
    public void Text_or_files_dragged_from_elsewhere_are_refused()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var clients = (ListBoxItem)UiHarness.Find<ListBox>(window, "UserFolderList").ContainerFromIndex(1)!;
        var text = new DataTransfer();
        text.Add(DataTransferItem.CreateText("not a message"));

        window.DragDrop(CenterOf(window, clients), RawDragEventType.DragEnter, text, DragDropEffects.Move, RawInputModifiers.None);
        window.DragDrop(CenterOf(window, clients), RawDragEventType.DragOver, text, DragDropEffects.Move, RawInputModifiers.None);
        Assert.DoesNotContain("dropTarget", clients.Classes);
        window.DragDrop(CenterOf(window, clients), RawDragEventType.Drop, text, DragDropEffects.Move, RawInputModifiers.None);
        UiHarness.Pump();
        harness.WaitForServer();
        Assert.Empty(harness.Server["Clients"].Messages);
        window.Close();
    }

    [AvaloniaFact]
    public void Dragging_a_row_of_a_selection_keeps_the_whole_selection()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var list = UiHarness.Find<ListBox>(window, "MessageList");
        list.Selection.Select(1);
        list.Selection.Select(2);
        list.Selection.Select(3);
        UiHarness.Pump();
        var row = (ListBoxItem)list.ContainerFromIndex(2)!;
        var start = CenterOf(window, row);

        // Press on a selected row, then move: a drag starts with the three of them.
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Point(0, 30), RawInputModifiers.LeftMouseButton);
        UiHarness.Pump();
        window.MouseUp(start + new Point(0, 30), MouseButton.Left);
        UiHarness.Pump();

        Assert.Equal(3, mailbox.SelectedMessages.Count);
        window.Close();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Keys reach the right place: the editor's Escape, the shortcuts typed in the reader's web view.</summary>
public sealed class ViewKeyboardUiTests
{
    [AvaloniaFact]
    public void Escape_does_not_close_the_message_while_a_dialog_is_shown_over_it()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var host = Assert.Single(shell.ComposeWindows);
        var composeWindow = Assert.Single(window.ChildWindows);
        host.Compose.To = "ada@example.org";
        host.Compose.Subject = "Planning";
        host.Compose.Body = "Hello";

        _ = host.Compose.ScheduleSendCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => host.Dialog is not null, "send later dialog");
        UiHarness.Find<TextBox>(composeWindow, "BodyBox").Focus();
        composeWindow.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        UiHarness.Pump();

        Assert.Single(shell.ComposeWindows);
        window.Close();
    }

    [AvaloniaFact]
    public void Escape_closes_the_message_when_nothing_is_open_over_it()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var composeWindow = Assert.Single(window.ChildWindows);
        UiHarness.Find<TextBox>(composeWindow, "SubjectBox").Focus();

        composeWindow.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 0, "message closed");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("s", false)]
    [InlineData("u", true)]
    public void Shortcuts_of_the_message_list_work_from_the_reader(string key, bool ctrl)
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var message = mailbox.Messages[0];
        mailbox.SelectedMessage = message;
        UiHarness.WaitUntil(() => !message.IsUnread, "message opened");
        var reader = window.GetVisualDescendants().OfType<MessageContentView>().First();

        reader.RunShortcut(ReaderMessage.Parse($"{{\"type\":\"key\",\"key\":\"{key}\",\"ctrl\":{(ctrl ? "true" : "false")}}}"));

        UiHarness.WaitUntil(() => ctrl ? message.IsUnread : message.IsFlagged, "shortcut applied to the message shown");
        window.Close();
    }

    [AvaloniaFact]
    public void Delete_from_the_reader_moves_the_message_to_trash()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var message = mailbox.Messages[0];
        mailbox.SelectedMessage = message;
        UiHarness.Pump();
        var reader = window.GetVisualDescendants().OfType<MessageContentView>().First();

        reader.RunShortcut(ReaderMessage.Parse("{\"type\":\"key\",\"key\":\"Delete\"}"));

        UiHarness.WaitUntil(() => !mailbox.Messages.Contains(message), "message moved to trash");
        window.Close();
    }
}

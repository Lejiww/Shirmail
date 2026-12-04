// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Message editors and opened messages live in their own, non-modal windows.</summary>
public sealed class WindowsUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window) Open()
    {
        var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaFact]
    public void Several_messages_can_be_written_at_once_while_the_mailbox_stays_usable()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;

        shell.NewMessageCommand.Execute(null);
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();

        Assert.Equal(2, shell.ComposeWindows.Count);
        Assert.Equal(2, window.ChildWindows.OfType<ComposeWindow>().Count(w => w.IsVisible));
        Assert.False(shell.HasOverlay);
        Assert.True(UiHarness.Find<Button>(window, "ComposeButton").IsEffectivelyEnabled);

        // The mailbox keeps working: select another message while both editors are open.
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[1];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "reading while composing");

        shell.ComposeWindows[0].Compose.Subject = "First";
        shell.ComposeWindows[1].Compose.Subject = "Second";
        UiHarness.Run(() => shell.ComposeWindows[1].Compose.CloseCommand.ExecuteAsync(null));
        Assert.Equal("First", Assert.Single(shell.ComposeWindows).Compose.Subject);
        Assert.Single(window.ChildWindows);
        window.Close();
    }

    [AvaloniaFact]
    public void File_dialogs_belong_to_the_active_editor_window_so_it_stays_in_front()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var editor = Assert.IsType<ComposeWindow>(Assert.Single(window.ChildWindows));

        // The headless platform never deactivates a window; on a desktop only the editor is active here.
        editor.Activate();
        UiHarness.Pump();
        Assert.Same(editor, Shirmail.Desktop.Services.AvaloniaFileDialogs.OwnerWindow([window, editor], window));
        Assert.Same(window, Shirmail.Desktop.Services.AvaloniaFileDialogs.OwnerWindow([], window));
        window.Close();
    }

    [AvaloniaFact]
    public void Closing_an_editor_window_saves_the_draft_and_reopening_it_activates_the_same_window()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var editor = Assert.IsType<ComposeWindow>(Assert.Single(window.ChildWindows));
        shell.ComposeWindows[0].Compose.Body = "Draft text";

        editor.Close(); // the window's close button
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 0, "editor closed");
        var mailbox = shell.Mailbox!;
        UiHarness.WaitUntil(() => mailbox.Unsent.HasItems, "draft saved");
        Assert.Empty(window.ChildWindows);

        var draft = Assert.Single(mailbox.Unsent.Items);
        mailbox.Unsent.EditCommand.Execute(draft);
        mailbox.Unsent.EditCommand.Execute(draft);
        UiHarness.Pump();
        Assert.Single(shell.ComposeWindows);
        Assert.Equal("Draft text", shell.ComposeWindows[0].Compose.Body);
        window.Close();
    }

    [AvaloniaFact]
    public void Closing_the_main_window_saves_open_drafts_first()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        shell.ComposeWindows[0].Compose.Subject = "Keep me";

        window.Close();
        UiHarness.WaitUntil(() => !window.IsVisible, "main window closed after the drafts");
        var drafts = UiHarness.Run(() => harness.Composer.ListAsync(shell.Mailbox!.Account.Id, CancellationToken.None));
        Assert.Equal("Keep me", Assert.Single(drafts).Subject);
    }

    [AvaloniaFact]
    public void Double_click_opens_the_message_in_its_own_window_and_replies_from_there()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var message = mailbox.Messages[2];
        Assert.True(message.IsUnread);

        var list = UiHarness.Find<ListBox>(window, "MessageList");
        var row = (Control)list.ContainerFromIndex(2)!;
        row.RaiseEvent(new Avalonia.Input.TappedEventArgs(Avalonia.Input.InputElement.DoubleTappedEvent, null!) { Source = row });
        UiHarness.WaitUntil(() => shell.MessageWindows.Count == 1 && shell.MessageWindows[0].Reading.IsLoaded, "message window loaded");

        var opened = Assert.Single(shell.MessageWindows);
        Assert.Same(message, opened.Message);
        var messageWindow = Assert.IsType<MessageWindow>(Assert.Single(window.ChildWindows));
        Assert.Equal(message.Subject, messageWindow.Title);
        UiHarness.WaitUntil(() => !message.IsUnread, "marked read");
        UiHarness.Capture(messageWindow, "message-window");

        shell.OpenMessageWindowCommand.Execute(message); // again: same window, no duplicate
        Assert.Single(shell.MessageWindows);

        UiHarness.Run(() => opened.ReplyCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.StartsWith("Re: ", Assert.Single(shell.ComposeWindows).Compose.Subject, StringComparison.Ordinal);

        messageWindow.Close();
        UiHarness.Pump();
        Assert.Empty(shell.MessageWindows);
        window.Close();
    }
}

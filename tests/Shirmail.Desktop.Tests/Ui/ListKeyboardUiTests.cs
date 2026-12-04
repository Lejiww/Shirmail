// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The shortcuts of the message list keep working on the row selected after a removal.</summary>
public sealed class ListKeyboardUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window, ListBox List) Open()
    {
        var harness = new UiHarness { UndoWindow = TimeSpan.FromMinutes(5) };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var list = UiHarness.Find<ListBox>(window, "MessageList");
        list.Selection.Select(0);
        UiHarness.Pump();
        Assert.True(list.ContainerFromIndex(0)!.Focus());
        UiHarness.Pump();
        return (harness, shell, window, list);
    }

    [AvaloniaFact]
    public void Delete_pressed_again_acts_on_the_next_message()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var count = mailbox.Messages.Count;
        var (first, second, third) = (mailbox.Messages[0], mailbox.Messages[1], mailbox.Messages[2]);

        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        UiHarness.WaitUntil(() => !mailbox.Messages.Contains(first), "the first message leaves the list");
        UiHarness.Pump();
        Assert.Same(second, mailbox.SelectedMessage);
        Assert.True(list.IsKeyboardFocusWithin);

        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        UiHarness.WaitUntil(() => !mailbox.Messages.Contains(second), "the second message leaves the list");
        UiHarness.Pump();
        Assert.Equal(count - 2, mailbox.Messages.Count);
        Assert.Same(third, mailbox.SelectedMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void A_removal_leaves_the_focus_where_it_is_outside_the_list()
    {
        var (harness, shell, window, list) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var search = UiHarness.Find<TextBox>(window, "SearchBox");
        Assert.True(search.Focus());
        UiHarness.Pump();

        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.True(search.IsFocused);
        Assert.False(list.IsKeyboardFocusWithin);
        window.Close();
    }
}

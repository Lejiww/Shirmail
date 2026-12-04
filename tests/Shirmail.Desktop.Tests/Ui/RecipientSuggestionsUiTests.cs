// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Typing a recipient offers the people of the local cache; the keyboard picks one.</summary>
public sealed class RecipientSuggestionsUiTests
{
    [AvaloniaTheory]
    [InlineData("lef")]
    [InlineData("jean")]
    public void Typing_part_of_a_name_offers_the_person_and_enter_takes_it(string typed)
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var composeWindow = Assert.Single(window.ChildWindows);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        var view = UiHarness.Find<ComposeView>(composeWindow, "Editor");
        var to = UiHarness.Find<RecipientBox>(composeWindow, "ToRecipients").InputBox;
        to.Focus();

        composeWindow.KeyTextInput(typed);
        UiHarness.WaitUntil(() => view.Suggestions.Count > 0, "suggestions shown");
        Assert.Equal("Jean Lefèvre", view.Suggestions[0].Name);
        Assert.Equal("jean.lefevre@example.org", view.Suggestions[0].Detail);
        UiHarness.Capture(composeWindow, $"compose-suggestions-{typed}");

        composeWindow.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        UiHarness.Pump();
        Assert.Equal("Jean Lefèvre <jean.lefevre@example.org>", compose.To);
        Assert.Equal("Jean Lefèvre", Assert.Single(compose.ToField.Chips).Label);
        Assert.Empty(view.Suggestions);
        Assert.Contains(shell.ComposeWindows, w => w.Compose == compose); // Enter took the suggestion, it did not send
        window.Close();
    }

    [AvaloniaFact]
    public void Escape_closes_the_suggestions_without_closing_the_message()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var composeWindow = Assert.Single(window.ChildWindows);
        var view = UiHarness.Find<ComposeView>(composeWindow, "Editor");
        UiHarness.Find<RecipientBox>(composeWindow, "ToRecipients").InputBox.Focus();

        composeWindow.KeyTextInput("so");
        UiHarness.WaitUntil(() => view.Suggestions.Count > 0, "suggestions shown");
        Assert.Equal("Sophie Martin", view.Suggestions[0].Name);
        composeWindow.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        UiHarness.Pump();

        Assert.Empty(view.Suggestions);
        Assert.Single(shell.ComposeWindows);

        // A second Escape closes the message, as before; what was typed stays as a draft.
        composeWindow.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 0, "message closed");
        Assert.Contains(UiHarness.Run(() => harness.Composer.ListAsync(shell.Mailbox!.Account.Id, CancellationToken.None)), d => d.To == "so");
        window.Close();
    }

    [AvaloniaFact]
    public void The_pointer_moves_the_highlight_and_enter_takes_the_one_under_it()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var composeWindow = Assert.Single(window.ChildWindows);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        var view = UiHarness.Find<ComposeView>(composeWindow, "Editor");
        UiHarness.Find<RecipientBox>(composeWindow, "ToRecipients").InputBox.Focus();

        composeWindow.KeyTextInput("a");
        UiHarness.WaitUntil(() => view.Suggestions.Count >= 2, "several suggestions");
        var list = UiHarness.Find<ListBox>(view, "RecipientList");
        var second = (ListBoxItem)list.ContainerFromIndex(1)!;
        var popup = (TopLevel)TopLevel.GetTopLevel(second)!;
        popup.MouseMove(second.TranslatePoint(new Point(10, second.Bounds.Height / 2), popup)!.Value, RawInputModifiers.None);
        UiHarness.Pump();

        Assert.Equal(1, list.SelectedIndex);
        var expected = view.Suggestions[1].Address.Address;
        composeWindow.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        UiHarness.Pump();
        Assert.Contains(expected, compose.To, StringComparison.Ordinal);
        window.Close();
    }
}

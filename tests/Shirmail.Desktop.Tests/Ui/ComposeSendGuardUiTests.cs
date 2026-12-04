// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>One send at a time: a second send and the automatic save wait for the one under way.</summary>
public sealed class ComposeSendGuardUiTests
{
    [AvaloniaFact]
    public void While_a_send_asks_a_question_nothing_else_sends_or_saves_and_the_sent_message_never_comes_back()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var account = shell.Mailbox!.Account;
        shell.NewMessageCommand.Execute(null);
        var composeWindow = Assert.Single(shell.ComposeWindows);
        var compose = composeWindow.Compose;
        compose.To = "Ada <ada@example.org>";
        compose.Body = "Sans objet.";

        var sending = compose.SendCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => composeWindow.Overlay is not null, "no-subject confirmation");
        var question = composeWindow.Overlay!;

        // Meanwhile: the other ways to send are off, a second send and the automatic save do nothing.
        Assert.False(compose.SendCommand.CanExecute(null));
        Assert.False(compose.ScheduleSendCommand.CanExecute(null));
        UiHarness.Run(() => compose.SendAndArchiveCommand.ExecuteAsync(null));
        compose.Body = "Sans objet, encore.";
        UiHarness.Run(compose.AutoSaveAsync);
        Assert.Same(question, composeWindow.Overlay);
        Assert.Empty(UiHarness.Run(() => harness.Composer.ListAsync(account.Id, CancellationToken.None)));

        question.ConfirmCommand.Execute(null);
        UiHarness.Run(() => sending);
        UiHarness.Run(compose.AutoSaveAsync);

        Assert.Single(harness.Smtp.Sent);
        Assert.Empty(UiHarness.Run(() => harness.Composer.ListAsync(account.Id, CancellationToken.None)));
        Assert.Empty(shell.ComposeWindows);
        window.Close();
    }

    [AvaloniaFact]
    public void A_new_confirmation_in_the_editor_cancels_the_one_left_open()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        var composeWindow = Assert.Single(shell.ComposeWindows);

        var first = composeWindow.ConfirmAsync("First", "Message", "OK", destructive: false);
        var second = composeWindow.ConfirmAsync("Second", "Message", "OK", destructive: false);

        Assert.False(UiHarness.Run(() => first));
        Assert.Equal("Second", composeWindow.Overlay!.Title);
        composeWindow.Overlay.ConfirmCommand.Execute(null);
        Assert.True(UiHarness.Run(() => second));
        Assert.Null(composeWindow.Overlay);
        window.Close();
    }
}

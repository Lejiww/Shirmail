// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>A sent message waits a few seconds in the outbox: "Undo" makes it a draft again and reopens it.</summary>
public sealed class UndoSendUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window, ComposeViewModel Compose) Write()
    {
        var harness = new UiHarness();
        harness.Session.Current = harness.Session.Current with { UndoSendSeconds = 1 };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        compose.To = "Ada <ada@example.org>";
        compose.Subject = "Devis";
        compose.Body = "Voici le devis.";
        return (harness, shell, window, compose);
    }

    [AvaloniaFact]
    public void Undoing_the_sending_reopens_the_message_and_nothing_is_sent()
    {
        var (harness, shell, window, compose) = Write();
        using var _ = harness;

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        Assert.Empty(shell.ComposeWindows);
        Assert.Equal("Sending your message…", shell.Undo!.Text);
        Assert.Empty(harness.Smtp.Sent);

        shell.Undo.UndoCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.ComposeWindows.Count == 1, "message reopened");
        var reopened = shell.ComposeWindows[0].Compose;
        Assert.Equal("Devis", reopened.Subject);
        Assert.Equal("Voici le devis.", reopened.Body);
        Assert.Equal("Ada <ada@example.org>", reopened.To);
        Assert.Empty(UiHarness.Run(() => harness.Outbox.ListAsync(shell.Mailbox!.Account.Id, CancellationToken.None)));

        // Even once the delay is over, nothing leaves.
        harness.Time.Advance(TimeSpan.FromSeconds(5));
        UiHarness.Run(() => harness.OutboxProcessor.SendPendingAsync(shell.Mailbox!.Account.Id, CancellationToken.None));
        Assert.Empty(harness.Smtp.Sent);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_undo_the_message_leaves_when_the_delay_is_over()
    {
        var (harness, shell, window, compose) = Write();
        using var _ = harness;

        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        Assert.Empty(harness.Smtp.Sent);

        // Before its time, a pass of the outbox (the automatic synchronization) leaves it waiting.
        UiHarness.Run(() => harness.OutboxProcessor.SendPendingAsync(shell.Mailbox!.Account.Id, CancellationToken.None));
        Assert.Empty(harness.Smtp.Sent);

        harness.Time.Advance(TimeSpan.FromSeconds(2));
        UiHarness.WaitUntil(() => harness.Smtp.Sent.Count == 1, "sent once the delay is over");
        UiHarness.WaitUntil(() => !shell.HasUndo, "undo offer withdrawn");
        Assert.Equal(["ada@example.org"], harness.Smtp.Sent[0].Recipients);
        window.Close();
    }
}

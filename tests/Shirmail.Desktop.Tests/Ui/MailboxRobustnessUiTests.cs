// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Application.Mail;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The list when things go wrong: failed actions, changes refused, searches overtaken, the account left.</summary>
public sealed class MailboxRobustnessUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(TimeSpan? undo = null)
    {
        var harness = new UiHarness { UndoWindow = undo ?? TimeSpan.Zero };
        harness.Server["Spam"].Add("Maître Dupont", "dupont@notaires.test", "Acte de vente", "L'acte notarié est prêt.", UiHarness.Now.AddDays(-400), seen: true);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaFact]
    public void A_removal_that_fails_brings_the_rows_back()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var first = mailbox.Messages[0];
        var total = mailbox.Messages.Count;

        Assert.ThrowsAny<InvalidOperationException>(() => UiHarness.Run(() =>
            mailbox.RemoveNowAsync([first], (_, _) => throw new InvalidOperationException("storage failed"))));

        Assert.Equal(total, mailbox.Messages.Count);
        Assert.Contains(mailbox.Messages, m => m.Key == first.Key);

        // Not hidden any more: a later refresh keeps it too.
        UiHarness.Run(() => mailbox.RefreshFromCacheAsync(CancellationToken.None));
        Assert.Contains(mailbox.Messages, m => m.Key == first.Key);
        window.Close();
    }

    [AvaloniaFact]
    public void A_change_that_is_not_made_gives_the_rows_their_state_back()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var row = mailbox.Messages.First(m => m.IsUnread);
        var before = row.Summary;

        UiHarness.Run(() => mailbox.ChangeRowsAsync([row], r => r.Summary with { Flags = r.Summary.Flags | MessageMarks.Seen }, () => Task.FromResult(false)));
        Assert.True(row.IsUnread);
        Assert.Equal(before, row.Summary);
        Assert.Equal(harness.Localizer["action.notApplied"], shell.StatusMessage);

        Assert.ThrowsAny<InvalidOperationException>(() => UiHarness.Run(() =>
            mailbox.ChangeRowsAsync([row], r => r.Summary with { Flags = r.Summary.Flags | MessageMarks.Seen }, () => throw new InvalidOperationException("failed"))));
        Assert.True(row.IsUnread);
        window.Close();
    }

    [AvaloniaFact]
    public void The_result_of_a_server_search_overtaken_by_a_new_search_is_not_shown()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SearchText = "notarié";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Server.HeldFolders["Spam"] = held;

        var search = mailbox.SearchServerCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => mailbox.IsSearchingServer, "server search running");
        mailbox.SearchText = "facture";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        var invite = mailbox.ServerSearchText;
        held.SetResult();
        UiHarness.Run(() => search);

        Assert.Equal(harness.Localizer["search.server.invite"], invite);
        Assert.Equal(invite, mailbox.ServerSearchText);
        Assert.DoesNotContain(mailbox.Messages, m => m.Subject == "Acte de vente");
        window.Close();
    }

    [AvaloniaFact]
    public void The_cancel_button_stops_a_server_search()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SearchText = "notarié";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        harness.Server.HeldFolders["Spam"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var search = mailbox.SearchServerCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => mailbox.IsSearchingServer, "server search running");
        mailbox.SearchServerCancelCommand.Execute(null);
        UiHarness.Run(() => search);

        Assert.False(mailbox.IsSearchingServer);
        Assert.Equal(harness.Localizer["search.server.cancelled"], mailbox.ServerSearchText);
        window.Close();
    }

    [AvaloniaFact]
    public void Leaving_the_account_applies_what_waited_for_its_undo_delay_without_touching_the_old_list()
    {
        var (harness, shell, window) = Open(TimeSpan.FromMinutes(5));
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var first = mailbox.Messages[0];
        mailbox.SelectedMessage = first;
        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));
        Assert.True(mailbox.HasPendingRemoval);
        var shown = mailbox.Messages.Count;

        mailbox.Dispose();
        UiHarness.WaitUntil(
            () =>
            {
                harness.WaitForServer();
                return harness.Server["Trash"].Messages.Values.Any(m => m.Message.Subject == first.Subject);
            },
            "the delete reached the server");

        Assert.False(mailbox.HasPendingRemoval);
        Assert.Equal(shown, mailbox.Messages.Count);
        window.Close();
    }
}

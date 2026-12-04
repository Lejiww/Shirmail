// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Application.Mail;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// The shell under pressure: background loops that survive a failure, the network coming back at any moment,
/// mail announced by the server sorted like any other, pages and questions closed the way their buttons do.
/// </summary>
public sealed class ShellRobustnessUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open()
    {
        var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaFact]
    public void The_network_coming_back_while_a_pass_runs_never_throws()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;

        // Raised by the system on its own thread, at any moment: before, between and during passes.
        for (var i = 0; i < 5; i++)
        {
            harness.Network.RaiseAvailable();
            Thread.Sleep(30);
            harness.Network.RaiseAvailable();
            UiHarness.Pump();
        }

        UiHarness.WaitUntil(() => !shell.IsSyncing, "passes done");
        Assert.Equal(0, shell.BackgroundFailures);
        window.Close();
        shell.Dispose();
        harness.Network.RaiseAvailable();
    }

    [AvaloniaFact]
    public void A_failed_background_pass_is_counted_and_the_next_one_runs()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var runs = 0;

        UiHarness.Run(() => shell.RunPassAsync("test", () => throw new InvalidOperationException("boom"), CancellationToken.None));
        UiHarness.Run(() => shell.RunPassAsync("test", () =>
        {
            runs++;
            return Task.CompletedTask;
        }, CancellationToken.None));

        Assert.Equal(1, shell.BackgroundFailures);
        Assert.Equal(1, runs);
        window.Close();
    }

    [AvaloniaFact]
    public void A_message_of_a_blocked_sender_announced_by_the_server_goes_to_spam_without_a_notification()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => harness.Senders.AddAsync("spammer@example.net", SenderListKind.Blocked, CancellationToken.None));
        shell.IsWindowActive = false;
        var mailbox = shell.Mailbox!;
        var before = mailbox.Messages.Count;

        harness.Server["INBOX"].Add("Promo", "spammer@example.net", "Gagnez", "Cliquez.", UiHarness.Now.AddMinutes(1), seen: false);
        UiHarness.Run(() => shell.SyncInboxAsync(mailbox.Account.Id, CancellationToken.None));
        harness.WaitForServer();
        UiHarness.Run(() => mailbox.RefreshFromCacheAsync(CancellationToken.None));

        Assert.Equal(before, mailbox.Messages.Count);
        Assert.DoesNotContain(mailbox.Messages, m => m.Subject == "Gagnez");
        Assert.Contains(harness.Server["Spam"].Messages.Values, m => m.Message.Subject == "Gagnez");
        Assert.Empty(harness.Notifier.Shown);
        window.Close();
    }

    [AvaloniaFact]
    public void Escape_on_the_templates_page_asks_before_losing_a_template_being_written()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenTemplatesCommand.ExecuteAsync(null));
        var page = Assert.IsType<TemplatesViewModel>(shell.Overlay);
        page.NewCommand.Execute(null);
        page.EditName = "Thanks";
        Assert.True(page.HasChanges);

        shell.CloseOverlayCommand.Execute(null);
        UiHarness.Pump();
        var question = Assert.IsType<ConfirmViewModel>(shell.Overlay);

        question.CancelCommand.Execute(null);
        UiHarness.Pump();
        Assert.Same(page, shell.Overlay);

        shell.CloseOverlayCommand.Execute(null);
        UiHarness.Pump();
        Assert.IsType<ConfirmViewModel>(shell.Overlay).ConfirmCommand.Execute(null);
        UiHarness.Pump();
        Assert.Null(shell.Overlay);
        window.Close();
    }

    [AvaloniaFact]
    public void Escape_on_the_triage_closes_it_like_its_button_and_refreshes_the_list()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.Server.Add("Archive", SpecialFolder.Archive);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        var mailbox = shell.Mailbox!;
        var total = mailbox.Messages.Count;
        shell.OpenTriageCommand.Execute(null);
        var triage = Assert.IsType<TriageViewModel>(shell.Overlay);
        UiHarness.Run(() => triage.ArchiveCommand.ExecuteAsync(null));

        shell.CloseOverlayCommand.Execute(null);

        Assert.Null(shell.Overlay);
        UiHarness.WaitUntil(() => mailbox.Messages.Count == total - 1, "the archived message left the list");
        window.Close();
    }

    [AvaloniaFact]
    public void Two_quick_keys_in_the_triage_act_on_one_message_once()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.Server.Add("Archive", SpecialFolder.Archive);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        shell.OpenTriageCommand.Execute(null);
        var triage = Assert.IsType<TriageViewModel>(shell.Overlay);
        var first = triage.Current!;

        var archive = triage.ArchiveCommand.ExecuteAsync(null);
        var trash = triage.TrashCommand.ExecuteAsync(null);
        UiHarness.Run(() => Task.WhenAll(archive, trash));

        Assert.NotSame(first, triage.Current);
        Assert.Equal(harness.Localizer.Format("triage.last.Archive", ("subject", first.Subject)), triage.LastText);
        harness.WaitForServer();
        Assert.Contains(harness.Server["Archive"].Messages.Values, m => m.Message.Subject == first.Subject);
        Assert.DoesNotContain(harness.Server["Trash"].Messages.Values, m => m.Message.Subject == first.Subject);
        window.Close();
    }

    [AvaloniaFact]
    public void A_question_replaced_by_a_page_gets_its_safe_answer()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var answer = shell.ConfirmAsync("Title", "Message", "OK", destructive: true);
        Assert.IsType<ConfirmViewModel>(shell.Overlay);

        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));

        Assert.IsType<SettingsViewModel>(shell.Overlay);
        Assert.True(answer.IsCompleted);
        Assert.False(UiHarness.Run(() => answer));
        window.Close();
    }

    [AvaloniaFact]
    public void A_question_asked_over_another_one_brings_it_back_once_answered()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var first = shell.ConfirmAsync("First", "Message", "OK", destructive: false);
        var below = Assert.IsType<ConfirmViewModel>(shell.Overlay);
        var second = shell.ConfirmAsync("Second", "Message", "OK", destructive: false);

        Assert.IsType<ConfirmViewModel>(shell.Overlay).ConfirmCommand.Execute(null);
        UiHarness.Pump();

        Assert.True(UiHarness.Run(() => second));
        Assert.Same(below, shell.Overlay);
        Assert.False(first.IsCompleted);
        below.CancelCommand.Execute(null);
        Assert.False(UiHarness.Run(() => first));
        Assert.Null(shell.Overlay);
        window.Close();
    }
}

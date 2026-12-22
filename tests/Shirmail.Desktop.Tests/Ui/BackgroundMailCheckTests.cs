// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

public sealed class BackgroundMailCheckTests
{
    private static BackgroundMailCheck Check(UiHarness harness) => new(
        new AccountQueries(harness.Accounts),
        harness.Queries,
        harness.OutboxProcessor,
        new SynchronizeAndSort(harness.Sync, harness.Senders, harness.Rules),
        harness.Session,
        harness.Localizer,
        harness.Notifier,
        NullLogger<BackgroundMailCheck>.Instance);

    [AvaloniaFact]
    public void With_no_window_the_new_mail_is_fetched_and_notified()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var check = Check(harness);
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));
        harness.Notifier.Shown.Clear();

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        var failed = UiHarness.Run(() => check.RunAsync(CancellationToken.None));

        Assert.Equal(0, failed);
        var (_, body) = Assert.Single(harness.Notifier.Shown);
        Assert.Equal("1 new message", body);
    }

    [AvaloniaFact]
    public void With_no_window_nothing_is_notified_when_notifications_are_off()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var check = Check(harness);
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));
        harness.Notifier.Shown.Clear();
        harness.Session.Current = harness.Session.Current with { NotificationsEnabled = false };

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));

        Assert.Empty(harness.Notifier.Shown);
    }

    [AvaloniaFact]
    public void With_no_window_the_settings_of_an_account_win_over_those_of_all_accounts()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        var check = Check(harness);
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));
        harness.Notifier.Shown.Clear();
        harness.Session.Current = harness.Session.Current with { NotificationsEnabled = false };
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, true, new AccountNotifications { NewMailDetail = NotificationDetail.SenderAndSubject }, CancellationToken.None));

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));

        Assert.Equal(("helene@example.org", "Pierre: Rendez-vous demain"), Assert.Single(harness.Notifier.Shown));
        Assert.Equal(new NotificationSource(account.Id, "helene@example.org"), harness.Notifier.LastSource);
    }

    [AvaloniaFact]
    public void With_no_window_the_name_given_to_the_account_is_the_title_and_names_its_channel()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.Accounts.UpdateAsync(account with { MenuName = "Work" }, CancellationToken.None));
        var check = Check(harness);
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));
        harness.Notifier.Shown.Clear();
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, true, new AccountNotifications { Rules = true }, CancellationToken.None));
        var rule = MailRule.Simple(account.Id, "Bills", RuleField.Subject, "Facture 12", RuleAction.Flag, null) with { Actions = [new RuleStep(RuleAction.Notify, Value: "A bill arrived")] };
        UiHarness.Run(() => harness.Rules.SaveAsync(rule, CancellationToken.None));

        harness.Server["INBOX"].Add("EDF", "factures@edf.example.org", "Facture 12", "Votre facture.", UiHarness.Now.AddMinutes(5), messageId: "<f12@edf.example.org>");
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));

        Assert.NotEmpty(harness.Notifier.Shown);
        Assert.All(harness.Notifier.Shown, shown => Assert.Equal("Work", shown.Title));
        Assert.Contains(harness.Notifier.Shown, shown => shown.Body == "A bill arrived");
        Assert.Equal(new NotificationSource(account.Id, "Work"), harness.Notifier.LastSource);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_no_window_what_a_rule_asks_to_notify_is_shown_unless_the_account_turned_it_off(bool rules)
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        var check = Check(harness);
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));
        harness.Notifier.Shown.Clear();
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, false, new AccountNotifications { Rules = rules }, CancellationToken.None));
        var rule = MailRule.Simple(account.Id, "Bills", RuleField.Subject, "Facture 12", RuleAction.Flag, null) with { Actions = [new RuleStep(RuleAction.Notify, Value: "A bill arrived")] };
        UiHarness.Run(() => harness.Rules.SaveAsync(rule, CancellationToken.None));

        harness.Server["INBOX"].Add("EDF", "factures@edf.example.org", "Facture 12", "Votre facture.", UiHarness.Now.AddMinutes(5), messageId: "<f12@edf.example.org>");
        UiHarness.Run(() => check.RunAsync(CancellationToken.None));

        if (rules)
        {
            Assert.Equal(("helene@example.org", "A bill arrived"), Assert.Single(harness.Notifier.Shown));
            Assert.NotNull(harness.Notifier.LastRoute);
        }
        else
        {
            Assert.Empty(harness.Notifier.Shown);
        }
    }

    [AvaloniaFact]
    public void Out_of_sight_a_check_asked_by_the_system_notifies_through_the_window()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.IsWindowActive = false;

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.CheckMailAsync(CancellationToken.None));

        var (title, body) = Assert.Single(harness.Notifier.Shown);
        Assert.Equal(shell.Mailbox!.Account.EmailAddress, title);
        Assert.Equal("1 new message", body);
        window.Close();
    }

    [AvaloniaFact]
    public void A_check_asked_a_moment_after_the_last_one_is_skipped_and_the_next_one_at_the_interval_runs()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.IsWindowActive = false;
        UiHarness.Run(() => shell.CheckMailAsync(CancellationToken.None));

        // Asked again by another schedule a minute later: the same work is not done twice.
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        UiHarness.Run(() => shell.CheckMailAsync(CancellationToken.None));
        Assert.Empty(harness.Notifier.Shown);

        harness.Time.Advance(harness.Session.Current.MailCheckInterval());
        UiHarness.Run(() => shell.CheckMailAsync(CancellationToken.None));
        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
        window.Close();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;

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
}

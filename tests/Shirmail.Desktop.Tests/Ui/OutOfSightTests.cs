// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Calendar;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Shirmail started or woken up by a phone with nothing on screen: no window exists in these tests.</summary>
public sealed class OutOfSightTests
{
    /// <summary>The shell as a phone starts it out of sight, its mail read and its accounts watched.</summary>
    private static ShellViewModel Start(UiHarness harness)
    {
        var shell = harness.CreateShell();
        shell.IsWindowActive = false;
        harness.Pace.IsInSight = false;
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.WaitUntil(() => harness.Server.Watching >= shell.Accounts.Count, "every INBOX watched");
        harness.Notifier.Shown.Clear();
        return shell;
    }

    private static void Receive(UiHarness harness) =>
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));

    private static void ReceiveBill(UiHarness harness) =>
        harness.Server["INBOX"].Add("EDF", "factures@edf.example.org", "Facture 12", "Votre facture.", UiHarness.Now.AddMinutes(5), messageId: "<f12@edf.example.org>");

    /// <summary>The system wakes the phone up after the interval of the settings.</summary>
    private static void Check(UiHarness harness, ShellViewModel shell)
    {
        harness.Time.Advance(harness.Session.Current.MailCheckInterval());
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: true, CancellationToken.None));
    }

    [AvaloniaFact]
    public void With_nothing_on_screen_a_message_announced_by_the_server_is_notified_at_once()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        Start(harness);

        Receive(harness);
        harness.Server.AnnounceInboxChange();

        UiHarness.WaitUntil(() => harness.Notifier.Shown.Count > 0, "new mail notified");
        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
    }

    [AvaloniaFact]
    public void A_message_that_arrived_during_a_change_of_network_is_notified_once_it_is_over()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        Start(harness);

        // Nobody is told: the connection that waited belonged to the former network.
        Receive(harness);
        harness.Network.RaiseAvailable();

        UiHarness.WaitUntil(() => harness.Notifier.Shown.Count > 0, "new mail notified");
        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_message_that_arrived_while_Shirmail_was_stopped_is_notified_when_it_starts_again(bool checksMail)
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        Start(harness);

        // Stopped by the phone, or by a crash, then started again with nothing on screen.
        Receive(harness);
        var again = harness.CreateShell();
        again.IsWindowActive = false;
        UiHarness.Run(() => again.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => again.CatchUpAsync(checksMail, CancellationToken.None));

        UiHarness.WaitUntil(() => harness.Notifier.Shown.Count > 0, "new mail notified");
        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
    }

    [AvaloniaFact]
    public void Mail_seen_arriving_in_the_window_is_not_notified_once_it_is_hidden()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        shell.IsWindowActive = true;
        Receive(harness);
        Check(harness, shell);

        shell.IsWindowActive = false;
        Check(harness, shell);

        Assert.Empty(harness.Notifier.Shown);
    }

    [AvaloniaFact]
    public void A_message_in_an_inbox_the_user_had_emptied_is_notified()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        harness.Server["INBOX"].Messages.Clear();
        Check(harness, shell);
        Assert.Empty(harness.Notifier.Shown);

        Receive(harness);
        Check(harness, shell);

        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
    }

    [AvaloniaFact]
    public void With_nothing_on_screen_a_check_notifies_the_new_mail()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);

        Receive(harness);
        Check(harness, shell);

        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
    }

    [AvaloniaFact]
    public void With_nothing_on_screen_nothing_is_notified_when_notifications_are_off()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        harness.Session.Current = harness.Session.Current with { NotificationsEnabled = false };

        Receive(harness);
        Check(harness, shell);

        Assert.Empty(harness.Notifier.Shown);
    }

    [AvaloniaFact]
    public void With_nothing_on_screen_the_settings_of_an_account_win_over_those_of_all_accounts()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        harness.Session.Current = harness.Session.Current with { NotificationsEnabled = false };
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, true, new AccountNotifications { NewMailDetail = NotificationDetail.SenderAndSubject }, CancellationToken.None));
        var shell = Start(harness);

        Receive(harness);
        Check(harness, shell);

        Assert.Equal(("helene@example.org", "Pierre: Rendez-vous demain"), Assert.Single(harness.Notifier.Shown));
        Assert.Equal(new NotificationSource(account.Id, "helene@example.org"), harness.Notifier.LastSource);
    }

    [AvaloniaFact]
    public void With_nothing_on_screen_the_name_given_to_the_account_is_the_title_and_names_its_channel()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.Accounts.UpdateAsync(account with { MenuName = "Work" }, CancellationToken.None));
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, true, new AccountNotifications { Rules = true }, CancellationToken.None));
        var rule = MailRule.Simple(account.Id, "Bills", RuleField.Subject, "Facture 12", RuleAction.Flag, null) with { Actions = [new RuleStep(RuleAction.Notify, Value: "A bill arrived")] };
        UiHarness.Run(() => harness.Rules.SaveAsync(rule, CancellationToken.None));
        var shell = Start(harness);

        ReceiveBill(harness);
        Check(harness, shell);

        Assert.NotEmpty(harness.Notifier.Shown);
        Assert.All(harness.Notifier.Shown, shown => Assert.Equal("Work", shown.Title));
        Assert.Contains(harness.Notifier.Shown, shown => shown.Body == "A bill arrived");
        Assert.Equal(new NotificationSource(account.Id, "Work"), harness.Notifier.LastSource);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_nothing_on_screen_what_a_rule_asks_to_notify_is_shown_unless_the_account_turned_it_off(bool rules)
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, false, new AccountNotifications { Rules = rules }, CancellationToken.None));
        var rule = MailRule.Simple(account.Id, "Bills", RuleField.Subject, "Facture 12", RuleAction.Flag, null) with { Actions = [new RuleStep(RuleAction.Notify, Value: "A bill arrived")] };
        UiHarness.Run(() => harness.Rules.SaveAsync(rule, CancellationToken.None));
        var shell = Start(harness);

        ReceiveBill(harness);
        Check(harness, shell);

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
    public void A_check_asked_a_moment_after_the_last_one_is_skipped_and_the_next_one_at_the_interval_runs()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: true, CancellationToken.None));

        // Asked again by another schedule a minute later: the same work is not done twice.
        Receive(harness);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: true, CancellationToken.None));
        Assert.Empty(harness.Notifier.Shown);

        Check(harness, shell);
        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
    }

    /// <summary>The screen goes off on mobile data: no server is listened to any more.</summary>
    private static void Rest(UiHarness harness)
    {
        harness.Pace.IsOnMobileData = true;
        harness.Pace.IsScreenOn = false;
        UiHarness.WaitUntil(() => harness.Server.Watching == 0, "nothing listened to");
    }

    [AvaloniaFact]
    public void With_the_screen_off_on_mobile_data_new_mail_is_notified_by_the_check_a_quarter_of_an_hour_later()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: true, CancellationToken.None));
        Rest(harness);
        Assert.Equal(TimeSpan.FromMinutes(15), shell.CheckInterval);
        Assert.Equal(TimeSpan.FromMinutes(15), UiHarness.Run(() => shell.UntilNextDueAsync(shell.CheckInterval, CancellationToken.None)));

        // At the interval of the settings, nothing is asked to the server.
        Receive(harness);
        harness.Server.AnnounceInboxChange();
        harness.Time.Advance(harness.Session.Current.MailCheckInterval());
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: true, CancellationToken.None));
        Assert.Empty(harness.Notifier.Shown);

        harness.Time.Advance(TimeSpan.FromMinutes(10));
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: true, CancellationToken.None));

        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
        Assert.Equal(0, harness.Server.Watching);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mail_that_arrived_with_the_screen_off_on_mobile_data_is_notified_once_the_screen_is_on_or_Wi_Fi_is_back(bool screen)
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        Start(harness);
        Rest(harness);
        Receive(harness);

        if (screen)
        {
            harness.Pace.IsScreenOn = true;
        }
        else
        {
            harness.Pace.IsOnMobileData = false;
        }

        UiHarness.WaitUntil(() => harness.Notifier.Shown.Count > 0, "new mail notified");
        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
    }

    [AvaloniaFact]
    public void Who_prefers_instant_mail_is_told_at_once_with_the_screen_off_on_mobile_data()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        Rest(harness);

        harness.Session.Current = harness.Session.Current with { InstantMailOnMobileData = true };
        UiHarness.WaitUntil(() => harness.Server.Watching >= shell.Accounts.Count, "every INBOX watched");
        Assert.Equal(harness.Session.Current.MailCheckInterval(), shell.CheckInterval);
        Receive(harness);
        harness.Server.AnnounceInboxChange();
        UiHarness.WaitUntil(() => harness.Notifier.Shown.Count > 0, "new mail notified");
        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);

        // Changed back, the servers are left alone again.
        harness.Session.Current = harness.Session.Current with { InstantMailOnMobileData = false };
        UiHarness.WaitUntil(() => harness.Server.Watching == 0, "nothing listened to");
        Assert.Equal(TimeSpan.FromMinutes(15), shell.CheckInterval);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Without_a_network_no_server_is_tried_and_the_mail_is_notified_once_it_is_back(bool screenOff)
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: true, CancellationToken.None));
        if (screenOff)
        {
            Rest(harness);
        }

        // The phone cuts mobile data for the night.
        harness.Server.FailWith = ProbeOutcome.Unreachable;
        harness.Pace.HasNetwork = false;
        UiHarness.WaitUntil(() => harness.Server.Watching == 0, "nothing listened to");
        Receive(harness);
        var tried = harness.Server.Connections;
        for (var i = 0; i < 3; i++)
        {
            harness.Time.Advance(TimeSpan.FromMinutes(15));
            UiHarness.Run(() => shell.CatchUpAsync(checksMail: true, CancellationToken.None));
        }

        Assert.Equal(tried, harness.Server.Connections);
        Assert.Empty(harness.Notifier.Shown);

        harness.Server.FailWith = null;
        harness.Network.RaiseAvailable();
        harness.Pace.HasNetwork = true;

        UiHarness.WaitUntil(() => harness.Notifier.Shown.Count > 0, "new mail notified");
        Assert.Equal("1 new message", Assert.Single(harness.Notifier.Shown).Body);
    }

    /// <summary>Counts how many times the calendars are asked for.</summary>
    private sealed class CountingCalendars : ICalendarServer
    {
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);

        public Task<Uri?> DiscoverAsync(Account account, MailCredentials credentials, CancellationToken cancellationToken) =>
            Task.FromResult<Uri?>(new Uri("https://calendars.example.org/ada/"));

        public Task<IReadOnlyList<RemoteCalendar>> ListCalendarsAsync(Uri home, MailCredentials credentials, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            return Task.FromResult<IReadOnlyList<RemoteCalendar>>([]);
        }

        public Task<IReadOnlyList<RemoteObject>> ListObjectsAsync(Uri calendar, MailCredentials credentials, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RemoteObject>> GetObjectsAsync(Uri calendar, IReadOnlyList<Uri> hrefs, MailCredentials credentials, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RemoteWrite> PutAsync(Uri href, string data, string? etag, MailCredentials credentials, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteAsync(Uri href, string? etag, MailCredentials credentials, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [AvaloniaFact]
    public void With_the_screen_off_on_mobile_data_the_calendars_are_synchronized_with_the_checks_of_the_mail_only()
    {
        using var harness = new UiHarness();
        var calendars = new CountingCalendars();
        harness.CalendarServer = calendars;
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        UiHarness.WaitUntil(() => calendars.Asked == 1, "calendars synchronized at the start");

        // Listening, they follow their own interval.
        harness.Time.Advance(ShellViewModel.CalendarSyncInterval);
        UiHarness.Run(() => shell.SyncCalendarsIfDueAsync(withMail: false, CancellationToken.None));
        Assert.Equal(2, calendars.Asked);
        Rest(harness);

        // The phone wakes up for something else: nothing is asked to the server.
        for (var i = 0; i < 2; i++)
        {
            harness.Time.Advance(ShellViewModel.CalendarSyncInterval);
            UiHarness.Run(() => shell.SyncCalendarsIfDueAsync(withMail: false, CancellationToken.None));
            UiHarness.Run(() => shell.CatchUpAsync(checksMail: false, CancellationToken.None));
        }

        Assert.Equal(2, calendars.Asked);

        harness.Time.Advance(ShellViewModel.CalendarSyncInterval);
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: true, CancellationToken.None));
        Assert.Equal(3, calendars.Asked);

        // Listening again, they are read without waiting for the mail.
        harness.Time.Advance(ShellViewModel.CalendarSyncInterval);
        harness.Pace.IsScreenOn = true;
        UiHarness.Run(() => shell.SyncCalendarsIfDueAsync(withMail: false, CancellationToken.None));
        Assert.Equal(4, calendars.Asked);
    }

    [AvaloniaFact]
    public void Back_in_sight_the_counters_left_aside_by_the_checks_are_read()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        Check(harness, shell);
        harness.Server["Drafts"].Add("Ada", "ada@example.org", "Another draft", "Draft body.", UiHarness.Now, seen: true);
        Check(harness, shell);
        int Drafts() => UiHarness.Run(() => harness.MailStore.GetAllFoldersAsync(CancellationToken.None)).Single(f => f.Path == "Drafts").TotalCount;
        var before = Drafts();

        harness.Pace.IsInSight = true;
        shell.IsWindowActive = true;

        UiHarness.WaitUntil(() => Drafts() == before + 1, "the counters read again");
    }

    [AvaloniaFact]
    public void A_wake_up_without_a_check_sends_reminds_and_brings_back_what_is_due()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        var shell = Start(harness);
        var snoozed = shell.Mailbox!.Messages[0].Summary;
        var now = harness.Time.GetUtcNow();
        var calendar = UiHarness.Run(() => harness.Calendar!.Setup.EnsureAsync([account], CancellationToken.None))[0];
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(
            new CalendarEvent
            {
                CalendarId = calendar.Id,
                Uid = CalendarEvent.NewUid(),
                Title = "Dentist",
                Start = now.AddMinutes(60),
                End = now.AddMinutes(90),
                TimeZone = "UTC",
                Reminders = [TimeSpan.FromMinutes(20)],
            },
            CancellationToken.None));
        UiHarness.Run(() => harness.Snooze.SnoozeAsync([snoozed.Key], now.AddMinutes(30), CancellationToken.None));
        UiHarness.Run(() => harness.Composer.SaveAsync(
            harness.Composer.CreateNew(account) with { To = "ada@example.org", Subject = "Later", Body = "Hi", ScheduledAt = now.AddMinutes(20) },
            CancellationToken.None));

        // The phone sleeps until the first of them, then until the next.
        TimeSpan Next() => UiHarness.Run(() => shell.UntilNextDueAsync(TimeSpan.FromHours(2), CancellationToken.None));
        Assert.InRange(Next(), TimeSpan.Zero, WatchInbox.RenewEvery);
        harness.Server.SupportsIdle = false;
        harness.Network.RaiseAvailable();
        UiHarness.WaitUntil(() => Next() > WatchInbox.RenewEvery, "no connection to renew");
        Assert.Equal(TimeSpan.FromMinutes(20), Next());

        harness.Time.Advance(TimeSpan.FromMinutes(20));
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: false, CancellationToken.None));
        Assert.Single(harness.Smtp.Sent);
        Assert.Equal(TimeSpan.FromMinutes(10), Next());

        harness.Time.Advance(TimeSpan.FromMinutes(10));
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: false, CancellationToken.None));
        Assert.Contains(shell.Mailbox.Messages, m => m.Summary.Key == snoozed.Key);
        Assert.Equal(TimeSpan.FromMinutes(10), Next());

        harness.Time.Advance(TimeSpan.FromMinutes(10));
        UiHarness.Run(() => shell.CatchUpAsync(checksMail: false, CancellationToken.None));
        Assert.Contains(harness.Notifier.Shown, shown => shown.Body == "Event · Today at 12:00 PM");
        Assert.Equal(TimeSpan.FromHours(2), Next());
    }
}

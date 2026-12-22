// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

public sealed class NotificationsUiTests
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
    public void New_mail_in_the_background_raises_a_notification_without_content_by_default()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        Assert.Equal("Shirmail (12)", shell.WindowTitle);
        shell.IsWindowActive = false;

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        var (title, body) = Assert.Single(harness.Notifier.Shown);
        Assert.Equal(shell.Mailbox!.Account.EmailAddress, title);
        Assert.Equal("1 new message", body);
        Assert.DoesNotContain("Rendez-vous", body, StringComparison.Ordinal);
        Assert.Equal("Shirmail (13)", shell.WindowTitle);
        window.Close();
    }

    [AvaloniaFact]
    public void Content_is_shown_only_when_the_user_allowed_it()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.Session.Current = harness.Session.Current with { NotificationDetail = NotificationDetail.SenderAndSubject };
        shell.IsWindowActive = false;

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        Assert.Equal("Pierre: Rendez-vous demain", harness.Notifier.Shown.Single().Body);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(NotificationDetail.Account, "1 new message")]
    [InlineData(NotificationDetail.Sender, "From Pierre")]
    [InlineData(NotificationDetail.SenderAndSubject, "Pierre: Rendez-vous demain")]
    [InlineData(NotificationDetail.Everything, "Pierre: Rendez-vous demain\nÀ demain, devant la gare à 9 h.")]
    public void Each_level_of_detail_says_what_it_promises_under_the_address_of_the_account(NotificationDetail detail, string expected)
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.Session.Current = harness.Session.Current with { NotificationDetail = detail };
        shell.IsWindowActive = false;

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain, devant la gare à 9 h.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        var (title, body) = Assert.Single(harness.Notifier.Shown);
        Assert.Equal(shell.Mailbox!.Account.EmailAddress, title);
        Assert.Equal(expected, body);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("Work", "Work")]
    [InlineData("", "helene@example.org")]
    public void The_title_is_the_name_given_to_the_account_or_its_address_never_the_sender_name(string name, string expected)
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.Accounts.UpdateAsync(account with { MenuName = name, DisplayName = "Hélène Martin" }, CancellationToken.None));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.IsWindowActive = false;

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        Assert.Equal((expected, "1 new message"), Assert.Single(harness.Notifier.Shown));
        window.Close();
    }

    [AvaloniaFact]
    public void Several_new_messages_name_their_senders_and_count_the_others()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.Session.Current = harness.Session.Current with { NotificationDetail = NotificationDetail.Sender };
        shell.IsWindowActive = false;

        var inbox = harness.Server["INBOX"];
        inbox.Add("Pierre", "pierre@example.org", "Un", "x", UiHarness.Now.AddMinutes(5));
        inbox.Add("Marie", "marie@example.org", "Deux", "x", UiHarness.Now.AddMinutes(6));
        inbox.Add("Luc", "luc@example.org", "Trois", "x", UiHarness.Now.AddMinutes(7));
        inbox.Add("Zoé", "zoe@example.org", "Quatre", "x", UiHarness.Now.AddMinutes(8));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        Assert.Equal("4 new messages from Zoé, Luc, Marie and 1 other", harness.Notifier.Shown.Single().Body);
        window.Close();
    }

    [AvaloniaFact]
    public void Pressing_the_notification_shows_the_message_as_if_it_had_been_clicked_in_the_list()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.IsWindowActive = false;

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Single(harness.Notifier.Shown);

        // Elsewhere before pressing it: another folder, the calendar.
        var mailbox = shell.Mailbox!;
        mailbox.SelectedFolder = mailbox.SystemFolders.First(f => f.Folder.Role == Domain.Mail.SpecialFolder.Sent);
        UiHarness.Run(mailbox.WhenListLoadedAsync);
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        var activated = 0;
        shell.ActivateRequested += (_, _) => activated++;

        harness.Notifier.LastClicked!.Invoke();
        UiHarness.WaitUntil(() => shell.Mailbox?.SelectedMessage?.Subject == "Rendez-vous demain", "the new message shown");
        Assert.Equal(1, activated);
        Assert.False(shell.IsCalendarShown);
        Assert.Equal(Domain.Mail.SpecialFolder.Inbox, shell.Mailbox!.SelectedFolder?.Folder.Role);
        UiHarness.WaitUntil(() => shell.Mailbox.Reading.Message?.Subject == "Rendez-vous demain", "the message in the reading pane");
        window.Close();
    }

    [AvaloniaFact]
    public void Pressing_the_notification_during_a_search_leaves_the_search_and_shows_the_message()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.IsWindowActive = false;
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        // A search that does not find the new message, in the folder it arrived in.
        var mailbox = shell.Mailbox!;
        mailbox.SearchText = "zzz-nothing";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        Assert.True(mailbox.IsSearchActive);
        Assert.DoesNotContain(mailbox.Messages, m => m.Subject == "Rendez-vous demain");

        harness.Notifier.LastClicked!.Invoke();
        UiHarness.WaitUntil(() => shell.Mailbox?.SelectedMessage?.Subject == "Rendez-vous demain", "the new message shown");
        Assert.False(shell.Mailbox!.IsSearchActive);
        window.Close();
    }

    [AvaloniaFact]
    public void A_notification_names_its_message_so_that_an_application_started_again_opens_it()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.IsWindowActive = false;
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        var route = Assert.IsType<string>(harness.Notifier.LastRoute);
        window.Close();

        // Another shell, as after the system stopped the application: it knows nothing of the notification but its text.
        var restarted = harness.CreateShell();
        var again = harness.ShowMainWindow(restarted);
        UiHarness.Run(() => restarted.InitializeAsync(CancellationToken.None));
        var sent = restarted.Mailbox!.SystemFolders.First(f => f.Folder.Role == Domain.Mail.SpecialFolder.Sent);
        restarted.Mailbox.SelectedFolder = sent;
        UiHarness.Run(restarted.Mailbox.WhenListLoadedAsync);

        Assert.True(UiHarness.Run(() => restarted.OpenRouteAsync(route)));
        UiHarness.WaitUntil(() => restarted.Mailbox?.SelectedMessage?.Subject == "Rendez-vous demain", "the message of the notification shown");
        Assert.Equal(Domain.Mail.SpecialFolder.Inbox, restarted.Mailbox!.SelectedFolder?.Folder.Role);
        again.Close();
    }

    [AvaloniaFact]
    public void A_message_moved_since_its_notification_opens_where_it_is_now()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        shell.IsWindowActive = false;
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5), messageId: "<demain@example.org>");
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        var route = Assert.IsType<string>(harness.Notifier.LastRoute);

        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Subject == "Rendez-vous demain");
        UiHarness.Run(() => mailbox.MoveToCommand.ExecuteAsync(mailbox.MoveTargets.First(f => ReferenceEquals(f, mailbox.UserFolders[0]))));
        UiHarness.WaitUntil(() => mailbox.Messages.All(m => m.Subject != "Rendez-vous demain"), "the message moved");
        harness.WaitForServer();
        // Its new folder is read (the message has another key there), then the user goes back to the inbox.
        var inbox = mailbox.SelectedFolder!;
        mailbox.SelectedFolder = mailbox.UserFolders[0];
        UiHarness.WaitUntil(() => mailbox.Messages.Any(m => m.Subject == "Rendez-vous demain"), "the message in its new folder");
        mailbox.SelectedFolder = inbox;
        UiHarness.Run(mailbox.WhenListLoadedAsync);

        Assert.True(UiHarness.Run(() => shell.OpenRouteAsync(route)));
        UiHarness.WaitUntil(() => shell.Mailbox?.SelectedMessage?.Subject == "Rendez-vous demain", "the message shown where it is");
        Assert.False(shell.Mailbox!.SelectedFolder!.IsSystem);
        window.Close();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mail|not-an-account|1|2|")]
    [InlineData("mail|0f8fad5bd9cb469fa16570867728950e|x|2|")]
    [InlineData("other|0f8fad5bd9cb469fa16570867728950e|1|2|")]
    public void A_text_that_is_not_a_route_opens_nothing(string? route) =>
        Assert.False(NotifiedMail.TryParseRoute(route, out _, out _));

    [Fact]
    public void A_route_gives_back_the_account_the_folder_and_the_message()
    {
        var account = new Domain.Accounts.AccountId(Guid.NewGuid());
        var target = new NotifiedMail(new Domain.Mail.FolderId(7), null, "<a|b@example.org>");
        Assert.True(NotifiedMail.TryParseRoute(target.ToRoute(account), out var readAccount, out var read));
        Assert.Equal(account, readAccount);
        Assert.Equal(target, read);

        var keyed = new NotifiedMail(null, new Domain.Mail.MessageKey(42));
        Assert.True(NotifiedMail.TryParseRoute(keyed.ToRoute(account), out _, out read));
        Assert.Equal(keyed, read);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Settings_offer_four_levels_each_with_an_example_notification(AppTheme theme, string language)
    {
        var harness = new UiHarness(language, theme: theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        using var _ = harness;
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = shell.OpenedSettings!;
        settings.SelectedSection = settings.Sections.First(s => s.Section == SettingsSection.Notifications);
        UiHarness.Pump();

        Assert.Equal(4, settings.NotificationDetailOptions.Count);
        Assert.Equal(NotificationDetail.Account, settings.SelectedNotificationDetail!.Value);
        var examples = settings.NotificationDetailOptions.Select(o => o.PreviewBody).ToList();
        Assert.Equal(4, examples.Distinct().Count());
        Assert.All(settings.NotificationDetailOptions, o => Assert.Equal(language == "fr" ? "vous@example.com" : "you@example.com", o.PreviewTitle));
        Assert.Contains(language == "fr" ? "Rapport trimestriel" : "Quarterly report", examples[2], StringComparison.Ordinal);
        Assert.Contains(language == "fr" ? "troisième trimestre" : "third quarter", examples[3], StringComparison.Ordinal);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-notification-detail-{theme.ToString().ToLowerInvariant()}-{language}");

        settings.ChooseNotificationDetailCommand.Execute(settings.NotificationDetailOptions[3]);
        UiHarness.Run(() => settings.PendingSave);
        Assert.Equal(NotificationDetail.Everything, harness.Store.Saved!.NotificationDetail);
        Assert.True(harness.Store.Saved.NotificationsShowContent);
        Assert.True(settings.NotificationDetailOptions[3].IsSelected);
        Assert.False(settings.NotificationDetailOptions[0].IsSelected);
        window.Close();
    }

    [Fact]
    public void Older_preferences_keep_what_they_showed()
    {
        Assert.Equal(NotificationDetail.Account, new UserPreferences().Normalize().NotificationDetail);
        Assert.Equal(NotificationDetail.SenderAndSubject, new UserPreferences { NotificationsShowContent = true }.Normalize().NotificationDetail);
        Assert.Equal(NotificationDetail.Sender, new UserPreferences { NotificationDetail = NotificationDetail.Sender }.Normalize().NewMailDetail);
    }

    [AvaloniaFact]
    public void No_notification_when_the_window_is_in_front_or_notifications_are_off()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.Server["INBOX"].Add("A", "a@example.org", "One", "x", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Empty(harness.Notifier.Shown);

        harness.Session.Current = harness.Session.Current with { NotificationsEnabled = false };
        shell.IsWindowActive = false;
        harness.Server["INBOX"].Add("B", "b@example.org", "Two", "x", UiHarness.Now.AddMinutes(6));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Empty(harness.Notifier.Shown);
        window.Close();
    }

    [AvaloniaFact]
    public void Failures_retry_sooner_with_a_bounded_backoff_and_network_return_resets_it()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        Assert.Equal(ShellViewModel.AutoSyncInterval, shell.NextSyncDelay());

        harness.Server.FailWith = ProbeOutcome.Unreachable;
        var delays = new List<TimeSpan>();
        for (var i = 0; i < 6; i++)
        {
            UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
            delays.Add(shell.NextSyncDelay());
        }

        Assert.Equal([30, 60, 120, 240, 300, 300], delays.Select(d => (int)d.TotalSeconds));
        harness.Network.RaiseAvailable();
        Assert.Equal(ShellViewModel.AutoSyncInterval, shell.NextSyncDelay());
        window.Close();
    }

    [AvaloniaFact]
    public void The_mail_is_checked_at_the_interval_chosen_in_the_settings()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        Assert.Equal(["Every minute", "Every 2 minutes", "Every 5 minutes", "Every 10 minutes", "Every 15 minutes", "Every 30 minutes"],
            settings.MailCheckOptions.Select(o => o.Label));
        Assert.Equal(5, settings.SelectedMailCheck!.Value);

        settings.SelectedMailCheck = settings.MailCheckOptions.Single(o => o.Value == 1);
        Assert.Equal(TimeSpan.FromMinutes(1), shell.NextSyncDelay());

        // A failure retries sooner, never later than the interval chosen.
        harness.Server.FailWith = ProbeOutcome.Unreachable;
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Equal(TimeSpan.FromMinutes(1), shell.NextSyncDelay());
        window.Close();
    }

    [AvaloniaFact]
    public void Quick_changes_in_the_settings_are_saved_once_with_the_latest_values()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = shell.OpenedSettings!;
        var before = harness.Store.SaveCount;

        settings.TextScalePercent = 110;
        settings.TextScalePercent = 120;
        settings.NotificationsShowContent = true;
        UiHarness.Run(() => settings.PendingSave);

        Assert.Equal(before + 1, harness.Store.SaveCount);
        Assert.Equal(1.2, harness.Store.Saved!.TextScale, 3);
        Assert.True(harness.Store.Saved.NotificationsShowContent);
        window.Close();
    }

    [AvaloniaFact]
    public void Notification_preferences_are_saved_from_settings()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = shell.OpenedSettings!;
        Assert.True(settings.NotificationsEnabled);
        Assert.False(settings.NotificationsShowContent);

        settings.NotificationsShowContent = true;
        UiHarness.Run(() => settings.PendingSave);

        Assert.True(harness.Store.Saved!.NotificationsShowContent);
        Assert.True(new UserPreferences().NotificationsEnabled);
        window.Close();
    }
}

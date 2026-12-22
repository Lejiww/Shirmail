// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// The notification settings of all accounts and of each one: an account follows the shared ones until it is given
/// its own, which then win for its mail, its reminders and its rules.
/// </summary>
public sealed class AccountNotificationsUiTests
{
    private const string Helene = "helene@example.org";
    private const string Work = "work@example.org";

    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window) Open(AppTheme theme = AppTheme.Light, string language = "en", bool second = true)
    {
        var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        if (second)
        {
            UiHarness.Run(() => harness.AddAccountAsync("Work", Work));
        }

        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.SyncOtherAccountsAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static SettingsViewModel OpenSettings(ShellViewModel shell)
    {
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Notifications));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.WaitUntil(() => settings.NotificationScopes.Count > 1, "accounts listed");
        return settings;
    }

    private static Account Saved(UiHarness harness, SettingsViewModel settings, string address)
    {
        UiHarness.Run(() => settings.PendingNotificationSave);
        return UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)).Single(a => a.EmailAddress == address);
    }

    private static bool Shows(Window window, string name) => UiHarness.Find<Control>(window, name).IsEffectivelyVisible;

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void An_account_follows_the_settings_of_all_accounts_until_it_is_given_its_own(AppTheme theme, string language)
    {
        var (harness, shell, window) = Open(theme, language);
        using var _ = harness;
        var name = $"{theme.ToString().ToLowerInvariant()}-{language}";
        var settings = OpenSettings(shell);
        UiHarness.Pump();
        Assert.True(settings.SelectedNotificationScope!.IsAll);
        Assert.Equal([Helene, Work], settings.NotificationScopes.Skip(1).Select(s => s.Label).Order());
        Assert.True(Shows(window, "NotificationScopeBox"));
        Assert.True(Shows(window, "NotificationStyleBox"));
        Assert.False(Shows(window, "ShareNotificationsRow"));
        Assert.False(Shows(window, "AccountsApartRow"));
        settings.SelectedNewMailDuration = settings.NewMailDurationOptions.Single(o => o.Value == 30);

        // The account shares them: said, and nothing else to set.
        var work = settings.NotificationScopes.Single(s => s.Label == Work);
        settings.SelectedNotificationScope = work;
        UiHarness.Pump();
        Assert.True(settings.SharesNotifications);
        Assert.True(Shows(window, "ShareNotificationsBox"));
        foreach (var hidden in new[] { "NotificationStyleBox", "NewMailNotificationGroup", "ReminderNotificationGroup", "RuleNotificationGroup" })
        {
            Assert.False(Shows(window, hidden), hidden);
        }

        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-notifications-account-shared-{name}");
        Assert.Null(Saved(harness, settings, Work).Notifications);

        // Its own: a copy of the shared ones, then changed for it alone.
        settings.SharesNotifications = false;
        UiHarness.Pump();
        Assert.True(Shows(window, "NewMailNotificationGroup"));
        Assert.False(Shows(window, "NotificationStyleBox"));
        Assert.Equal(30, Saved(harness, settings, Work).Notifications!.NewMailSeconds);
        settings.ChooseNotificationDetailCommand.Execute(settings.NotificationDetailOptions.Single(o => o.Value == NotificationDetail.Everything));
        settings.SelectedRuleDuration = settings.RuleDurationOptions.Single(o => o.Value == 0);
        settings.ReminderNotificationsEnabled = false;
        var saved = Saved(harness, settings, Work);
        Assert.True(saved.NotifyNewMail);
        Assert.Equal((NotificationDetail.Everything, 30, false, true, 0),
            (saved.Notifications!.NewMailDetail, saved.Notifications.NewMailSeconds, saved.Notifications.Reminders, saved.Notifications.Rules, saved.Notifications.RuleSeconds));
        Assert.True(work.IsApart);
        Assert.Equal([saved.Id], harness.Notifier.KeptSources);
        UiHarness.Pump();
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-notifications-account-own-{name}");

        // The settings of all accounts, and the other account, are as they were.
        Assert.Equal((NotificationDetail.Account, 10, true), (harness.Session.Current.NewMailDetail, harness.Session.Current.RuleNotificationSeconds, harness.Session.Current.ReminderNotificationsEnabled));
        Assert.True(Saved(harness, settings, Helene).SharesNotificationSettings);
        settings.SelectedNotificationScope = settings.NotificationScopes[0];
        UiHarness.Pump();
        Assert.Equal(NotificationDetail.Account, settings.SelectedNotificationDetail!.Value);
        Assert.True(settings.ReminderNotificationsEnabled);
        Assert.True(Shows(window, "AccountsApartRow"));
        Assert.Contains(Work, settings.AccountsApartText, StringComparison.Ordinal);
        Assert.DoesNotContain(Helene, settings.AccountsApartText, StringComparison.Ordinal);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-notifications-accounts-apart-{name}");
        var list = UiHarness.Find<ComboBox>(window, "NotificationScopeBox");
        list.IsDropDownOpen = true;
        UiHarness.Pump();

        // The line chosen keeps the shade of the lists: its second line stays readable.
        var chosen = list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        Assert.True(list.TryFindResource("Brush.Selection", list.ActualThemeVariant, out var selection));
        Assert.Equal(((ISolidColorBrush)selection!).Color, Assert.IsAssignableFrom<ISolidColorBrush>(chosen.Background).Color);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-notifications-accounts-list-{name}");
        window.Close();
    }

    [AvaloniaFact]
    public void Every_account_is_brought_back_to_the_settings_of_all_accounts()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var settings = OpenSettings(shell);
        settings.SelectedNotificationScope = settings.NotificationScopes.Single(s => s.Label == Work);
        settings.SharesNotifications = false;
        settings.SelectedNotificationScope = settings.NotificationScopes.Single(s => s.Label == Helene);
        settings.SharesNotifications = false;
        settings.NotificationsEnabled = false;
        Assert.False(Saved(harness, settings, Helene).NotifyNewMail);

        settings.SelectedNotificationScope = settings.NotificationScopes[0];
        settings.ShareNotificationsWithEveryAccountCommand.Execute(null);
        Assert.All(new[] { Helene, Work }, address => Assert.True(Saved(harness, settings, address).SharesNotificationSettings));
        Assert.Empty(harness.Notifier.KeptSources!);
        Assert.False(settings.ShowsAccountsApart);
        Assert.True(harness.Session.Current.NotificationsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void An_account_silenced_before_is_shown_as_such_and_can_share_the_settings_again()
    {
        var (harness, shell, window) = Open(second: false);
        using var _ = harness;
        var account = shell.Accounts.Single().Account;
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, false, null, CancellationToken.None));

        // A single account needs no choice, unless it is set apart.
        var settings = OpenSettings(shell);
        UiHarness.Pump();
        Assert.True(Shows(window, "NotificationScopeBox"));
        settings.SelectedNotificationScope = settings.NotificationScopes[1];
        Assert.Equal("No new-mail notifications", settings.SelectedNotificationScope.StateText);
        Assert.False(settings.SharesNotifications);
        Assert.False(settings.NotificationsEnabled);
        Assert.True(settings.RuleNotificationsEnabled);

        settings.SharesNotifications = true;
        Assert.True(Saved(harness, settings, Helene).SharesNotificationSettings);
        Assert.True(settings.NotificationsEnabled);
        settings.SelectedNotificationScope = settings.NotificationScopes[0];
        UiHarness.Pump();
        Assert.False(Shows(window, "NotificationScopeBox"));
        window.Close();
    }

    [AvaloniaFact]
    public void Only_the_account_with_settings_of_its_own_notifies_when_the_others_are_silent()
    {
        var (harness, shell, window) = Open(second: false);
        using var _ = harness;
        shell.IsWindowActive = false;
        harness.Session.Current = harness.Session.Current with { NotificationsEnabled = false, NewMailNotificationSeconds = 5 };
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Un", "Un.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Empty(harness.Notifier.Shown);

        // Changed in the settings, without the accounts of the navigation being read again.
        var account = shell.Accounts.Single().Account;
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, true, new AccountNotifications { NewMailDetail = NotificationDetail.SenderAndSubject }, CancellationToken.None));
        harness.Server["INBOX"].Add("Paul", "paul@example.org", "Deux", "Deux.", UiHarness.Now.AddMinutes(6));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        Assert.Equal((Helene, "Paul: Deux"), Assert.Single(harness.Notifier.Shown));
        Assert.Equal(new NotificationSource(account.Id, Helene), harness.Notifier.LastSource);

        // The others are not sources of their own for the system.
        shell.ShowExampleNotification(NotificationKind.NewMail, Helene, "Example", account with { Notifications = null });
        Assert.Null(harness.Notifier.LastSource);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reminders_of_a_calendar_follow_the_settings_of_its_account(bool reminders)
    {
        var (harness, shell, window) = Open(second: false);
        using var _ = harness;
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        harness.Session.Current = harness.Session.Current with { ReminderNotificationsEnabled = !reminders };
        var account = shell.Accounts.Single().Account;
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, true, new AccountNotifications { Reminders = reminders, ReminderDetail = ReminderDetail.TitleAndPlace }, CancellationToken.None));
        var calendar = UiHarness.Run(() => harness.Calendar!.Queries.ListCalendarsAsync(CancellationToken.None)).First(c => c.AccountId == account.Id);
        var at = harness.Time.GetUtcNow().AddMinutes(20);
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(new CalendarEvent
        {
            CalendarId = calendar.Id,
            Uid = CalendarEvent.NewUid(),
            Title = "Dentist",
            Start = at,
            End = at.AddHours(1),
            TimeZone = "UTC",
            Location = "Rue de la Paix",
            Reminders = [TimeSpan.FromMinutes(15)],
        }, CancellationToken.None));
        harness.Time.Advance(TimeSpan.FromMinutes(6));
        UiHarness.Run(() => shell.CheckRemindersAsync(CancellationToken.None));
        UiHarness.Settle(200);

        if (reminders)
        {
            var (title, body) = Assert.Single(harness.Notifier.Shown);
            Assert.Equal(Helene, title);
            Assert.Contains("Rue de la Paix", body, StringComparison.Ordinal);
            Assert.Equal(account.Id, harness.Notifier.LastSource?.Account);
        }
        else
        {
            Assert.Empty(harness.Notifier.Shown);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Trying_a_notification_shows_it_as_the_account_would()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var settings = OpenSettings(shell);
        var tried = new List<(string Title, Account? Account)>();
        settings.ShowExample = (_, title, _, account) => tried.Add((title, account));

        settings.TryNotificationCommand.Execute(NotificationKind.NewMail);
        settings.SelectedNotificationScope = settings.NotificationScopes.Single(s => s.Label == Work);
        settings.SharesNotifications = false;
        settings.TryNotificationCommand.Execute(NotificationKind.NewMail);

        Assert.Null(tried[0].Account);
        Assert.Equal(Work, tried[1].Title);
        Assert.NotNull(tried[1].Account!.Notifications);
        window.Close();
    }

    [AvaloniaFact]
    public void The_page_of_the_system_is_offered_with_its_notifications_and_a_failure_is_said()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var settings = OpenSettings(shell);
        UiHarness.Pump();
        Assert.False(Shows(window, "SystemNotificationButton"));

        settings.SelectedNotificationStyle = settings.NotificationStyleOptions.Single(o => o.Value == NotificationStyle.System);
        UiHarness.Pump();
        Assert.True(Shows(window, "SystemNotificationButton"));
        settings.OpenSystemNotificationsCommand.Execute(null);
        Assert.Null(Assert.Single(harness.Notifier.OpenedSystemSettings));
        Assert.Empty(settings.SystemNotificationStatus);

        harness.Notifier.SystemSettingsOpen = false;
        settings.OpenSystemNotificationsCommand.Execute(null);
        UiHarness.Pump();
        Assert.Equal("The system's settings could not be opened.", settings.SystemNotificationStatus);
        Assert.True(Shows(window, "SystemNotificationFailure"));
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-notifications-system");

        // One page for the whole application on a computer: not offered for one account.
        settings.SelectedNotificationScope = settings.NotificationScopes[1];
        UiHarness.Pump();
        Assert.False(Shows(window, "SystemNotificationButton"));
        Assert.False(Shows(window, "SystemDurationNote"));

        // Its durations are ignored by the system: said next to them, once it has its own.
        settings.SharesNotifications = false;
        UiHarness.Pump();
        Assert.True(Shows(window, "SystemDurationNote"));
        Assert.False(Shows(window, "NotificationStyleBox"));
        window.Close();
    }

    [AvaloniaFact]
    public void The_settings_of_an_account_lead_to_its_notifications()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var work = shell.Accounts.Single(a => a.Account.EmailAddress == Work).Account.Id;
        UiHarness.Run(() => shell.OpenAccountSettingsAsync(work, AccountSettingsSection.General));
        UiHarness.Pump();
        UiHarness.Find<Control>(window, "NotificationsGroup").BringIntoView();
        UiHarness.Pump();
        UiHarness.Capture(window, "account-settings-notifications");
        Assert.True(Shows(window, "AccountNotificationsButton"));

        UiHarness.Run(() => Assert.IsType<AccountSettingsViewModel>(shell.Overlay).OpenNotificationsCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.OpenedSettings?.SelectedNotificationScope?.Id == work, "the account shown in the settings");
        Assert.Null(shell.Overlay);
        Assert.Equal(SettingsSection.Notifications, shell.OpenedSettings!.SelectedSection?.Section);
        window.Close();
    }

    [AvaloniaFact]
    public void An_account_removed_or_added_elsewhere_follows_in_the_settings_open()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var settings = OpenSettings(shell);
        var work = settings.NotificationScopes.Single(s => s.Label == Work);
        settings.SelectedNotificationScope = work;
        settings.SharesNotifications = false;
        Assert.NotNull(Saved(harness, settings, Work).Notifications);

        // Renamed: the same line stays chosen, with its settings.
        UiHarness.Run(() => settings.AccountsSection!.LoadAsync(CancellationToken.None));
        Assert.Same(work, settings.SelectedNotificationScope);
        Assert.False(settings.SharesNotifications);

        // Removed: back to all accounts.
        UiHarness.Run(() => harness.Accounts.DeleteAsync(work.Id!.Value, CancellationToken.None));
        UiHarness.Run(() => settings.AccountsSection!.LoadAsync(CancellationToken.None));
        Assert.True(settings.SelectedNotificationScope!.IsAll);
        Assert.Equal(2, settings.NotificationScopes.Count);
        window.Close();
    }
}

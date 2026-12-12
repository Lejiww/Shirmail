// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Calendar;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Shirmail's own notifications: one small window per notification in the corner of the screen, which stays as long
/// as the settings say for its kind (new mail, reminder, rule), is held by the pointer, and opens what it is about.
/// </summary>
public sealed class NotificationPopupsUiTests
{
    // The time each notification waits, decided by the test: the last asked for is released by the test.
    private sealed class Countdowns
    {
        public List<(TimeSpan Duration, TaskCompletionSource Done)> Asked { get; } = [];

        public Task Wait(TimeSpan duration, CancellationToken cancellationToken)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Asked.Add((duration, done));
            return done.Task.WaitAsync(cancellationToken);
        }
    }

    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, NotificationPopupHost Host, Countdowns Countdowns) Open(
        AppTheme theme = AppTheme.Light, string language = "en", bool calendar = false, bool archive = false)
    {
        var harness = new UiHarness(language, theme);
        if (archive)
        {
            harness.Server.Add("Archive", Shirmail.Domain.Mail.SpecialFolder.Archive);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        if (calendar)
        {
            UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        }

        var countdowns = new Countdowns();
        shell.Popups.Delay = countdowns.Wait;
        var host = new NotificationPopupHost(shell.Popups);
        return (harness, shell, window, host, countdowns);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void New_mail_shows_shirmail_s_notification_for_the_time_chosen_then_it_goes(AppTheme theme, string language)
    {
        var (harness, shell, window, host, countdowns) = Open(theme, language);
        using var _ = harness;
        using var __ = host;
        harness.Session.Current = harness.Session.Current with { NotificationDetail = NotificationDetail.SenderAndSubject, NewMailNotificationSeconds = 20 };
        shell.IsWindowActive = false;

        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        Assert.Empty(harness.Notifier.Shown);
        var popup = Assert.Single(shell.Popups.Items);
        Assert.Equal(NotificationKind.NewMail, popup.Kind);
        Assert.Equal("helene@example.org", popup.Title);
        Assert.Equal(language == "en" ? "Pierre: Rendez-vous demain" : "Pierre : Rendez-vous demain", popup.Body);
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single(countdowns.Asked).Duration);

        var shown = Assert.Single(host.Windows);
        UiHarness.Pump();
        Assert.True(shown.IsVisible);
        Assert.False(shown.ShowActivated);
        Assert.True(shown.Topmost);
        Assert.Equal(popup.Body, UiHarness.Find<TextBlock>(shown, "PopupBody").Text);
        UiHarness.Capture(shown, $"notification-popup-{theme.ToString().ToLowerInvariant()}-{language}");

        // The application's logo heads it, and its cross turns the red of the theme's close button under the pointer.
        Assert.True(UiHarness.Find<Image>(shown, "PopupLogo").IsVisible);
        AssertRedUnderPointer(shown, UiHarness.Find<Button>(shown, "PopupClose"), $"notification-popup-close-hover-{theme.ToString().ToLowerInvariant()}-{language}");

        // The pointer rests on it: its time stops, and starts again in full when the pointer leaves.
        popup.Hold();
        countdowns.Asked[0].Done.SetResult();
        UiHarness.Pump();
        Assert.Single(shell.Popups.Items);
        popup.Release();
        Assert.Equal(2, countdowns.Asked.Count);

        countdowns.Asked[1].Done.SetResult();
        UiHarness.WaitUntil(() => shell.Popups.Items.Count == 0, "notification gone");
        UiHarness.Pump();
        Assert.Empty(host.Windows);
        Assert.False(shown.IsVisible);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("read", AppTheme.Light, "en")]
    [InlineData("archive", AppTheme.Dark, "fr")]
    [InlineData("delete", AppTheme.Light, "en")]
    public void The_notification_of_one_message_acts_on_it_without_opening_the_window(string action, AppTheme theme, string language)
    {
        var (harness, shell, window, host, _) = Open(theme, language, archive: action == "archive");
        using var _1 = harness;
        using var _2 = host;
        shell.IsWindowActive = false;
        var activated = false;
        shell.ActivateRequested += (_, _) => activated = true;
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        var popup = Assert.Single(shell.Popups.Items);
        // "Archive" is offered only to an account that has an Archive folder.
        string[] expected = action == "archive" ? ["notify.action.read", "notify.action.archive", "notify.action.delete"] : ["notify.action.read", "notify.action.delete"];
        Assert.Equal(expected.Select(k => harness.Localizer[k]), popup.Actions.Select(a => a.Label));
        UiHarness.Pump();
        var shown = Assert.Single(host.Windows);
        Assert.True(UiHarness.Find<ItemsControl>(shown, "PopupActions").IsVisible);
        UiHarness.Capture(shown, $"notification-actions-{theme.ToString().ToLowerInvariant()}-{language}");

        popup.Actions.Single(a => a.Label == harness.Localizer[$"notify.action.{action}"]).Command.Execute(null);
        Assert.Empty(shell.Popups.Items);
        harness.WaitForServer();
        var inbox = harness.Server["INBOX"].Messages.Values.Where(m => m.Message.Subject == "Rendez-vous demain").ToList();
        switch (action)
        {
            case "read":
                UiHarness.WaitUntil(() => harness.Server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Rendez-vous demain").Message.Flags.HasFlag(Shirmail.Domain.Mail.MessageMarks.Seen), "marked read on the server");
                break;
            case "archive":
                UiHarness.WaitUntil(() => harness.Server["Archive"].Messages.Values.Any(m => m.Message.Subject == "Rendez-vous demain"), "archived on the server");
                break;
            default:
                UiHarness.WaitUntil(() => harness.Server["Trash"].Messages.Values.Any(m => m.Message.Subject == "Rendez-vous demain"), "in the Trash on the server");
                break;
        }

        Assert.NotNull(inbox);
        Assert.False(activated);
        if (action != "read")
        {
            UiHarness.WaitUntil(() => shell.Mailbox!.Messages.All(m => m.Summary.Subject != "Rendez-vous demain"), "gone from the list");
        }

        window.Close();
    }

    [AvaloniaFact]
    public void A_notification_about_several_messages_offers_no_action()
    {
        var (harness, shell, window, host, _) = Open();
        using var _1 = harness;
        using var _2 = host;
        shell.IsWindowActive = false;
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Un", "Un.", UiHarness.Now.AddMinutes(5));
        harness.Server["INBOX"].Add("Paul", "paul@example.org", "Deux", "Deux.", UiHarness.Now.AddMinutes(6));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        Assert.False(Assert.Single(shell.Popups.Items).HasActions);
        window.Close();
    }

    [AvaloniaFact]
    public void Pressing_the_notification_opens_the_message_and_closes_it()
    {
        var (harness, shell, window, host, _) = Open();
        using var _ = harness;
        using var __ = host;
        shell.IsWindowActive = false;
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        var popup = Assert.Single(shell.Popups.Items);
        popup.OpenCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.Mailbox?.SelectedMessage?.Summary.Subject == "Rendez-vous demain", "message opened");
        Assert.Empty(shell.Popups.Items);
        window.Close();
    }

    [AvaloniaFact]
    public void A_notification_set_to_stay_waits_until_it_is_closed_and_at_most_four_are_shown()
    {
        var (harness, shell, window, host, countdowns) = Open();
        using var _ = harness;
        using var __ = host;
        harness.Session.Current = harness.Session.Current with { RuleNotificationSeconds = 0 };

        shell.ShowExampleNotification(NotificationKind.Rule, "helene@example.org", "Invoice from Power Co");
        var stays = Assert.Single(shell.Popups.Items);
        Assert.True(stays.Stays);
        Assert.Empty(countdowns.Asked);

        for (var i = 0; i < 4; i++)
        {
            shell.ShowExampleNotification(NotificationKind.NewMail, "helene@example.org", $"Message {i}");
        }

        UiHarness.Pump();
        Assert.Equal(NotificationPopupsViewModel.MaxShown, shell.Popups.Items.Count);
        Assert.DoesNotContain(stays, shell.Popups.Items);
        Assert.Equal(4, host.Windows.Count);

        // Stacked from the bottom of the working area, the newest at the bottom.
        var tops = host.Windows.Select(w => w.Position.Y).ToList();
        Assert.Equal(tops.OrderBy(y => y), tops);

        UiHarness.Find<Button>(host.Windows[^1], "PopupClose").Command!.Execute(null);
        Assert.Equal(3, shell.Popups.Items.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void With_the_system_s_notifications_chosen_shirmail_shows_none_of_its_own()
    {
        var (harness, shell, window, host, _) = Open();
        using var _ = harness;
        using var __ = host;
        harness.Session.Current = harness.Session.Current with { NotificationStyle = NotificationStyle.System };
        shell.IsWindowActive = false;
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        Assert.Empty(shell.Popups.Items);
        Assert.Equal("helene@example.org", Assert.Single(harness.Notifier.Shown).Title);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(ReminderDetail.When, "Event · Today at ")]
    [InlineData(ReminderDetail.Title, "Dentist\nToday at ")]
    [InlineData(ReminderDetail.TitleAndPlace, "Dentist\nToday at ")]
    [InlineData(ReminderDetail.Everything, "Dentist\nToday at ")]
    public void A_reminder_has_its_own_notification_titled_by_the_account_and_staying_until_closed(ReminderDetail detail, string start)
    {
        var (harness, shell, window, host, countdowns) = Open(calendar: true);
        using var _ = harness;
        using var __ = host;
        harness.Session.Current = harness.Session.Current with { ReminderDetail = detail };
        var calendar = shell.CalendarPage!.Calendars[0].Calendar.Id;
        var at = harness.Time.GetUtcNow().AddMinutes(20);
        UiHarness.Run(() => harness.CalendarEvents.SaveAsync(new CalendarEvent
        {
            CalendarId = calendar,
            Uid = CalendarEvent.NewUid(),
            Title = "Dentist",
            Start = at,
            End = at.AddHours(1),
            TimeZone = "UTC",
            Location = "Rue de la Paix",
            Description = "Bring the X-rays.",
            Reminders = [TimeSpan.FromMinutes(15)],
        }, CancellationToken.None));
        UiHarness.Run(() => shell.CheckRemindersAsync(CancellationToken.None));
        harness.Time.Advance(TimeSpan.FromMinutes(6));
        UiHarness.Run(() => shell.CheckRemindersAsync(CancellationToken.None));

        UiHarness.WaitUntil(() => shell.Popups.Items.Count == 1, "reminder notification");
        var popup = shell.Popups.Items[0];
        Assert.Equal(NotificationKind.Reminder, popup.Kind);
        Assert.Equal("helene@example.org", popup.Title);
        Assert.StartsWith(start, popup.Body, StringComparison.Ordinal);
        Assert.Equal(detail >= ReminderDetail.TitleAndPlace, popup.Body.Contains("Rue de la Paix", StringComparison.Ordinal));
        Assert.Equal(detail == ReminderDetail.Everything, popup.Body.Contains("X-rays", StringComparison.Ordinal));
        Assert.True(popup.Stays);
        Assert.Empty(countdowns.Asked);
        popup.CloseCommand.Execute(null);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_settings_set_each_kind_on_its_own_and_try_it(AppTheme theme, string language)
    {
        var (harness, shell, window, host, countdowns) = Open(theme, language);
        using var _ = harness;
        using var __ = host;
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.Overlay);
        settings.Show(SettingsSection.Notifications);
        UiHarness.Pump();
        foreach (var name in new[] { "NotificationStyleBox", "NewMailDurationBox", "ReminderNotificationsBox", "ReminderDetailChoices", "ReminderDurationBox", "RuleNotificationsBox", "RuleDurationBox" })
        {
            Assert.True(UiHarness.Find<Control>(window, name).IsEffectivelyVisible, name);
        }

        Assert.Equal(6, settings.NewMailDurationOptions.Count);
        settings.SelectedNewMailDuration = settings.NewMailDurationOptions.Single(o => o.Value == 30);
        settings.SelectedReminderDuration = settings.ReminderDurationOptions.Single(o => o.Value == 60);
        settings.SelectedRuleDuration = settings.RuleDurationOptions.Single(o => o.Value == 5);
        settings.ChooseReminderDetailCommand.Execute(settings.ReminderDetailOptions.Single(o => o.Value == ReminderDetail.TitleAndPlace));
        settings.RuleNotificationsEnabled = false;
        var saved = harness.Session.Current;
        Assert.Equal((30, 60, 5, ReminderDetail.TitleAndPlace, false),
            (saved.NewMailNotificationSeconds, saved.ReminderNotificationSeconds, saved.RuleNotificationSeconds, saved.ReminderDetail, saved.RuleNotificationsEnabled));
        Assert.Equal("1 minute", settings.SelectedReminderDuration!.Label);
        Assert.Equal(language == "en" ? "Until I close it" : "Jusqu'à ce que je la ferme", settings.NewMailDurationOptions[^1].Label);
        UiHarness.Pump();
        UiHarness.Capture(window, $"settings-notifications-kinds-{theme.ToString().ToLowerInvariant()}-{language}");
        AssertRedUnderPointer(window, UiHarness.Find<Button>(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<SettingsView>().Single(), "CloseButton"), $"settings-close-hover-{theme.ToString().ToLowerInvariant()}-{language}");
        UiHarness.Find<Control>(window, "RuleDurationBox").BringIntoView();
        UiHarness.Pump();
        UiHarness.Capture(window, $"settings-notifications-reminders-{theme.ToString().ToLowerInvariant()}-{language}");

        // "Try": the example of the level chosen, for the time chosen.
        settings.TryNotificationCommand.Execute(NotificationKind.Reminder);
        var example = Assert.Single(shell.Popups.Items);
        Assert.Equal(NotificationKind.Reminder, example.Kind);
        Assert.Contains(language == "en" ? "Room 2" : "Salle 2", example.Body, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromMinutes(1), Assert.Single(countdowns.Asked).Duration);

        // The system's notifications: their duration is the system's, the choices are disabled and say why.
        settings.SelectedNotificationStyle = settings.NotificationStyleOptions.Single(o => o.Value == NotificationStyle.System);
        UiHarness.Pump();
        Assert.Equal(NotificationStyle.System, harness.Session.Current.NotificationStyle);
        Assert.False(UiHarness.Find<ComboBox>(window, "NewMailDurationBox").IsEnabled);
        Assert.True(UiHarness.Find<TextBlock>(window, "SystemDurationNote").IsVisible);
        window.Close();
    }

    // A closing cross turns the red of the theme's own close button under the pointer, glyph included.
    private static void AssertRedUnderPointer(Window window, Button close, string capture)
    {
        Assert.Contains("close", close.Classes);
        var pseudo = (Avalonia.Controls.IPseudoClasses)close.Classes;
        pseudo.Set(":pointerover", true);
        UiHarness.Pump();
        var presenter = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(close).OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single(c => c.Name == "PART_ContentPresenter");
        var red = ThemeColor(window, "Brush.Caption.Close");
        Assert.Equal(red, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(presenter.Background).Color);
        var glyph = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(close).OfType<TextBlock>().First();
        Assert.Equal(ThemeColor(window, "Brush.Caption.Close.Foreground"), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(glyph.Foreground).Color);
        // The cross sits exactly in the middle of its button.
        var icon = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(close).OfType<Shirmail.Desktop.Icons.IconView>().Single();
        Assert.Equal(close.Bounds.Width / 2, icon.Bounds.X + (icon.Bounds.Width / 2));

        UiHarness.Capture(window, capture);
        pseudo.Set(":pointerover", false);
        UiHarness.Pump();
    }

    private static Avalonia.Media.Color ThemeColor(Window window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var brush));
        return Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(brush).Color;
    }
}

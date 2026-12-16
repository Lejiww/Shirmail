// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Screenshots of the phone app for the presentation page, with the same fictitious mailbox as
/// <see cref="ShowcaseScreenshotTests"/>. The phone shell changes the whole process (class handlers, full-screen
/// dialogs), so these run only when asked for, on their own: SHIRMAIL_PHONE_SHOWCASE=1.
/// </summary>
public sealed class PhoneShowcaseScreenshotTests
{
    private const int PhoneWidth = 412;
    private const int PhoneHeight = 892;

    public static bool Requested => Environment.GetEnvironmentVariable("SHIRMAIL_PHONE_SHOWCASE") == "1";

    private static (UiHarness Harness, ShellViewModel Shell, Window Window) Open(AppTheme theme)
    {
        var harness = new UiHarness("en", theme, server: ShowcaseScreenshotTests.Mailbox(UiHarness.Now));
        harness.Localizer.DeviceVariant = "phone";
        harness.Localizer.HidesKeyboardShortcuts = true;
        DeviceTraits.IsPhone = true;
        UiHarness.Run(() => harness.AddAccountAsync(ShowcaseScreenshotTests.Persona, ShowcaseScreenshotTests.PersonaAddress));
        var shell = harness.CreateShell();
        var window = new Window { Content = new PhoneShellView { DataContext = shell }, Width = PhoneWidth, Height = PhoneHeight };
        window.Show();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Phone_inbox_and_message(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var suffix = theme.ToString().ToLowerInvariant();
        UiHarness.Capture(window, $"showcase-phone-inbox-{suffix}");

        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Emma Laurent");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();
        UiHarness.Capture(window, $"showcase-phone-message-{suffix}");
        window.Close();
    }

    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Phone_calendar_week(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        var page = shell.CalendarPage!;
        // The week to come: nothing in it is greyed as past.
        ShowcaseScreenshotTests.AddWeekEvents(harness, page, weeksAhead: 1);
        page.Mode = CalendarPeriod.Week;
        page.Anchor = page.Today.AddDays(7);
        UiHarness.Run(() => page.LoadAsync(CancellationToken.None));
        UiHarness.Pump();
        Assert.True(page.ShowsWeekList);
        UiHarness.Capture(window, $"showcase-phone-calendar-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Phone_pressing_a_notification_shows_its_message_over_whatever_was_open()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var view = window.GetVisualDescendants().OfType<PhoneShellView>().Single();
        shell.IsWindowActive = false;
        harness.Server["INBOX"].Add("Pierre", "pierre@example.org", "Rendez-vous demain", "À demain.", UiHarness.Now.AddMinutes(5));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        var route = Assert.IsType<string>(harness.Notifier.LastRoute);
        shell.IsWindowActive = true;

        // Left open before the press: another message on its own page, rows ticked.
        var mailbox = shell.Mailbox!;
        shell.OpenMessageWindowCommand.Execute(mailbox.Messages.First(m => m.Subject != "Rendez-vous demain"));
        mailbox.TogglePickCommand.Execute(mailbox.Messages.Last());
        UiHarness.Pump();
        Assert.Single(shell.MessageWindows);
        Assert.True(mailbox.IsPicking);

        Assert.True(UiHarness.Run(() => shell.OpenRouteAsync(route)));
        UiHarness.WaitUntil(() => shell.Mailbox?.SelectedMessage?.Subject == "Rendez-vous demain", "the message of the notification shown");
        UiHarness.WaitUntil(() => shell.MessageWindows.Count == 0, "the other message page closed");
        Assert.False(view.IsDrawerOpen);
        Assert.False(shell.Mailbox!.IsPicking);
        UiHarness.WaitUntil(() => shell.Mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Capture(window, "phone-notification-opened");
        // Back returns to the list, as from any message.
        Assert.True(view.GoBack());
        Assert.Null(shell.Mailbox.SelectedMessage);
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Phone_each_message_opened_in_turn_shows_its_own_text()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var view = window.GetVisualDescendants().OfType<PhoneShellView>().Single();
        var mailbox = shell.Mailbox!;
        foreach (var subject in mailbox.Messages.Take(4).Select(m => m.Subject).ToList())
        {
            mailbox.SelectedMessage = mailbox.Messages.First(m => m.Subject == subject);
            UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
            UiHarness.Settle(300);
            var shown = window.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Where(b => b.Name is "ReadingBody" or "FillReadingBody" && b.IsEffectivelyVisible)
                .Select(b => b.Inlines is { Count: > 0 } inlines ? inlines.Text : b.Text)
                .ToList();
            if (mailbox.Reading.ShowText)
            {
                Assert.NotEmpty(shown);
            }

            Assert.All(shown, text => Assert.Equal(mailbox.Reading.Body, text));
            Assert.True(view.GoBack());
            UiHarness.Settle(200);
        }

        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Phone_rules_page_and_editor()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        UiHarness.Run(() => shell.OpenRulesAsync(null));
        UiHarness.Pump();
        var rules = Assert.IsType<RulesViewModel>(shell.Overlay);
        UiHarness.Capture(window, "phone-rules-page");

        rules.NewCommand.Execute(null);
        UiHarness.Pump();
        UiHarness.Capture(window, "phone-rules-editor");

        // A rule is a page of its own: the list is hidden behind it, and every field fits the width.
        var view = window.GetVisualDescendants().OfType<RulesView>().Single();
        Assert.False(UiHarness.Find<DockPanel>(view, "RuleListPane").IsVisible);
        var editor = UiHarness.Find<DockPanel>(view, "RuleEditor");
        Assert.True(editor.Bounds.Width > PhoneWidth - 40, $"the rule has {editor.Bounds.Width:0} of {PhoneWidth}");
        foreach (var field in editor.GetVisualDescendants().OfType<Control>().Where(c => c is ComboBox or TextBox or Button && c.IsEffectivelyVisible))
        {
            var right = field.TranslatePoint(new Point(field.Bounds.Width, 0), window)!.Value.X;
            Assert.True(right <= PhoneWidth + 0.5, $"{field.Name} runs out of the screen ({right:0})");
        }

        rules.EditName = "Newsletters";
        rules.Root.Conditions[0].Value = "news@example.com";
        rules.Steps[0].Folder = rules.Steps[0].Folders[0];
        UiHarness.Run(() => rules.SaveCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.Single(rules.Items);

        // Back returns to the list, then leaves the page.
        Assert.True(view.GoBack());
        UiHarness.Pump();
        Assert.True(UiHarness.Find<DockPanel>(view, "RuleListPane").IsVisible);
        UiHarness.Capture(window, "phone-rules-list");
        Assert.False(view.GoBack());
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Phone_updates_in_the_settings_and_the_drawer()
    {
        var harness = new UiHarness("en", AppTheme.Light, server: ShowcaseScreenshotTests.Mailbox(UiHarness.Now));
        using var _ = harness;
        using var fake = new FakeUpdates(canInstall: false);
        var updates = harness.Updates = fake.CreateViewModel(harness);
        harness.Localizer.DeviceVariant = "phone";
        harness.Localizer.HidesKeyboardShortcuts = true;
        DeviceTraits.IsPhone = true;
        UiHarness.Run(() => harness.AddAccountAsync(ShowcaseScreenshotTests.Persona, ShowcaseScreenshotTests.PersonaAddress));
        var shell = harness.CreateShell();
        var window = new Window { Content = new PhoneShellView { DataContext = shell }, Width = PhoneWidth, Height = PhoneHeight };
        window.Show();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => updates.CheckCommand.ExecuteAsync(null));
        Assert.Equal(UpdateStage.Available, updates.Stage);

        UiHarness.Run(() => shell.OpenUpdatesCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.Capture(window, "phone-settings-updates");

        // The group fits the screen: no button nor text runs out of it.
        var group = UiHarness.Find<StackPanel>(window, "UpdatesGroup");
        Assert.True(group.IsEffectivelyVisible);
        foreach (var control in group.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBlock or ToggleSwitch && c.IsEffectivelyVisible))
        {
            var right = control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;
            Assert.True(right <= PhoneWidth + 0.5, $"{control.Name} runs out of the screen ({right:0})");
        }

        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Phone_message_menu_has_the_entries_about_its_sender()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Emma Laurent");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();

        var more = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "MoreButton" && b.IsEffectivelyVisible);
        var menu = Assert.IsType<MenuFlyout>(more.Flyout);
        menu.ShowAt(more);
        UiHarness.Settle(200);
        foreach (var name in new[] { "MoreUnsubscribe", "MoreDeleteAllFromSender", "MoreBlockSender" })
        {
            var item = menu.Items.OfType<MenuItem>().Single(i => i.Name == name);
            Assert.True(item.IsEffectivelyVisible, name);
            Assert.NotNull(item.Command);
            var right = item.TranslatePoint(new Point(item.Bounds.Width, 0), TopLevel.GetTopLevel(item)!)!.Value.X;
            Assert.True(item.Bounds.Width <= PhoneWidth && right <= PhoneWidth + 0.5, $"{name} runs out of the screen ({right:0})");
            foreach (var label in item.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
            {
                Assert.True(label.Bounds.Width >= label.TextLayout.Width - 0.5, $"« {label.Text} » is cut");
            }
        }

#pragma warning disable CS0618 // PNG is the default encoder; the options overload adds nothing here.
        (TopLevel.GetTopLevel(menu.Items.OfType<MenuItem>().First()) as TopLevel)?.CaptureRenderedFrame()?.Save(Path.Combine(UiHarness.ScreenshotDirectory, "phone-message-more.png"));
#pragma warning restore CS0618
        menu.Hide();
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Phone_message_of_a_mailing_list_offers_to_unsubscribe()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => harness.Server.Lists.ContainsKey(m.Summary.From?.Address ?? string.Empty));
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.CanUnsubscribe, "list message loaded");
        UiHarness.Settle(200);
        UiHarness.Capture(window, "phone-message-unsubscribe");

        // Offered where the phone shows it: by the subject when that row is on screen, and always in the menu.
        var button = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "UnsubscribeButton");
        if (button.IsEffectivelyVisible)
        {
            var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), window)!.Value.X;
            Assert.True(right <= PhoneWidth + 0.5, $"the button runs out of the screen ({right:0})");
            var subject = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "ReadingSubject");
            var subjectBottom = subject.TranslatePoint(new Point(0, subject.Bounds.Height), window)!.Value.Y;
            Assert.True(button.TranslatePoint(default, window)!.Value.Y >= subjectBottom - 0.5, "the button is drawn over the subject");
        }

        var more = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "MoreButton" && b.IsEffectivelyVisible);
        Assert.Contains(Assert.IsType<MenuFlyout>(more.Flyout).Items.OfType<MenuItem>(), i => i.Name == "MoreUnsubscribe");
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Phone_settings_backup_fits_the_screen()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.General));
        UiHarness.Pump();
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.Run(() => settings.BackupSettingsCommand.ExecuteAsync(null));
        UiHarness.Pump();
        var group = UiHarness.Find<StackPanel>(window, "BackupGroup");
        Assert.True(group.IsEffectivelyVisible);
        group.BringIntoView();
        UiHarness.Settle(200);
        UiHarness.Capture(window, "phone-settings-backup");
        foreach (var control in group.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBlock && c.IsEffectivelyVisible))
        {
            var left = control.TranslatePoint(default, window)!.Value.X;
            Assert.True(left >= -0.5 && left + control.Bounds.Width <= PhoneWidth + 0.5, $"{control.Name ?? control.GetType().Name} runs out of the screen");
        }

        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Phone_settings_show_the_space_of_each_account()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Downloads));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.WaitUntil(() => settings.StorageItems.Count > 0, "storage measured");
        UiHarness.Pump();
        var group = UiHarness.Find<StackPanel>(window, "StorageGroup");
        Assert.True(group.IsEffectivelyVisible);
        group.BringIntoView();
        UiHarness.Settle(200);
        UiHarness.Capture(window, "phone-settings-storage");
        foreach (var control in group.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBlock && c.IsEffectivelyVisible))
        {
            var left = control.TranslatePoint(default, window)!.Value.X;
            Assert.True(left >= -0.5 && left + control.Bounds.Width <= PhoneWidth + 0.5, $"{control.Name ?? control.GetType().Name} runs out of the screen");
        }

        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void Phone_snooze_offers_to_remind_only_if_nobody_replies()
    {
        var (harness, shell, window) = Open(AppTheme.Light);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        var snoozing = shell.SnoozeCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ScheduleSendViewModel, "snooze dialog");
        var dialog = (ScheduleSendViewModel)shell.Overlay!;
        dialog.UnlessReplied = true;
        UiHarness.Settle(200);
        var box = window.GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "UnlessRepliedBox");
        Assert.True(box.IsEffectivelyVisible);
        box.BringIntoView();
        UiHarness.Settle(200);
        UiHarness.Capture(window, "phone-snooze-unless-replied");
        var left = box.TranslatePoint(default, window)!.Value.X;
        Assert.True(left >= -0.5 && left + box.Bounds.Width <= PhoneWidth + 0.5, "the choice runs out of the screen");
        foreach (var text in box.GetVisualDescendants().OfType<TextBlock>())
        {
            var right = text.TranslatePoint(new Point(text.Bounds.Width, 0), window)!.Value.X;
            Assert.True(right <= PhoneWidth + 0.5, "the text of the choice runs out of the screen");
        }

        dialog.CancelCommand.Execute(null);
        UiHarness.Run(() => snoozing);
        window.Close();
    }
}

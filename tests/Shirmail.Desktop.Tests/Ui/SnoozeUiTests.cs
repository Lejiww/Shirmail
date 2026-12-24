// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Snooze: a message leaves the list until the time chosen, comes back unread, or at once from the Snoozed page.</summary>
public sealed class SnoozeUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void A_message_is_snoozed_comes_back_on_time_unread(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var message = mailbox.Messages[0];
        var subject = message.Summary.Subject;
        mailbox.SelectedMessage = message;
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");

        var snoozing = shell.SnoozeCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ScheduleSendViewModel, "snooze dialog");
        var dialog = (ScheduleSendViewModel)shell.Overlay!;
        Assert.Equal(harness.Localizer["snooze.title"], dialog.TitleText);
        UiHarness.Pump();
        UiHarness.Capture(window, $"snooze-dialog-{theme.ToString().ToLowerInvariant()}-{language}");
        dialog.SelectCommand.Execute(dialog.Options.Single(o => o.Key == "tomorrowMorning"));
        dialog.ConfirmCommand.Execute(null);
        UiHarness.Run(() => snoozing);

        Assert.DoesNotContain(mailbox.Messages, m => m.Summary.Subject == subject);
        Assert.Equal(1, shell.SnoozedCount);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Button>(window, "SnoozedNavButton").IsVisible);

        // The next morning, it is back, unread.
        harness.Time.Advance(TimeSpan.FromDays(1.5));
        UiHarness.Run(() => shell.WakeSnoozedAsync(CancellationToken.None));
        harness.WaitForServer();
        UiHarness.WaitUntil(() => mailbox.Messages.Any(m => m.Summary.Subject == subject), "message back");
        Assert.True(mailbox.Messages.First(m => m.Summary.Subject == subject).IsUnread);
        Assert.Equal(0, shell.SnoozedCount);
        window.Close();
    }

    /// <summary>The window is not in front (a phone in a pocket): the message that is back is told as mail that arrives, with the detail chosen.</summary>
    [AvaloniaTheory]
    [InlineData(NotificationDetail.Account, 1)]
    [InlineData(NotificationDetail.Sender, 1)]
    [InlineData(NotificationDetail.SenderAndSubject, 1)]
    [InlineData(NotificationDetail.Sender, 2)]
    [InlineData(NotificationDetail.SenderAndSubject, 2)]
    public void A_snoozed_message_that_is_back_out_of_sight_is_told(NotificationDetail detail, int count)
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        harness.Session.Current = harness.Session.Current with { NotificationDetail = detail };
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var chosen = shell.Mailbox!.Messages.Take(count).ToList();
        UiHarness.Run(() => harness.Snooze.SnoozeAsync([.. chosen.SelectMany(m => m.Keys)], harness.Time.GetUtcNow().AddHours(1), CancellationToken.None));

        shell.IsWindowActive = false;
        harness.Notifier.Shown.Clear();
        UiHarness.Run(() => shell.WakeSnoozedAsync(CancellationToken.None));
        Assert.Empty(harness.Notifier.Shown);
        harness.Time.Advance(TimeSpan.FromHours(1));
        UiHarness.Run(() => shell.WakeSnoozedAsync(CancellationToken.None));

        var (title, body) = Assert.Single(harness.Notifier.Shown);
        Assert.Equal(account.NameOrAddress, title);
        var back = harness.Localizer.Plural("snooze.back", count);
        Assert.Contains(back, body, StringComparison.Ordinal);
        Assert.All(chosen, m => Assert.Equal(detail != NotificationDetail.Account, body.Contains(m.Summary.From!.Name!, StringComparison.Ordinal)));
        Assert.All(chosen, m => Assert.Equal(detail == NotificationDetail.SenderAndSubject, body.Contains(m.Summary.Subject, StringComparison.Ordinal)));
        Assert.DoesNotContain(harness.Localizer.Plural("notify.count", count), body, StringComparison.Ordinal);

        // Told once, and pressing it opens the message.
        UiHarness.Run(() => shell.WakeSnoozedAsync(CancellationToken.None));
        Assert.Single(harness.Notifier.Shown);
        if (count == 1)
        {
            harness.Notifier.LastClicked!();
            UiHarness.WaitUntil(() => shell.Mailbox.SelectedMessage?.Summary.Key == chosen[0].Summary.Key, "message opened");
        }

        window.Close();
    }

    [AvaloniaFact]
    public void A_snoozed_message_back_in_a_window_in_front_or_of_an_account_kept_silent_gives_no_notification()
    {
        using var harness = new UiHarness();
        var account = UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        void Wake(bool isActive)
        {
            UiHarness.Run(() => harness.Snooze.SnoozeAsync(shell.Mailbox!.Messages[0].Keys, harness.Time.GetUtcNow().AddHours(1), CancellationToken.None));
            harness.Time.Advance(TimeSpan.FromHours(1));
            shell.IsWindowActive = isActive;
            UiHarness.Run(() => shell.WakeSnoozedAsync(CancellationToken.None));
            Assert.Equal(harness.Localizer.Plural("snooze.back", 1), shell.StatusMessage);
            Assert.Empty(harness.Notifier.Shown);
        }

        harness.Notifier.Shown.Clear();
        Wake(isActive: true);
        UiHarness.Run(() => harness.ManageAccounts.SetNotificationsAsync(account.Id, false, null, CancellationToken.None));
        Wake(isActive: false);
        window.Close();
    }

    [AvaloniaFact]
    public void A_snoozed_message_comes_back_at_once_from_the_snoozed_page()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var subject = mailbox.Messages[1].Summary.Subject;
        UiHarness.Run(() => harness.Snooze.SnoozeAsync(mailbox.Messages[1].Keys, UiHarness.Now.AddDays(3), CancellationToken.None));

        UiHarness.Run(() => shell.OpenSnoozedCommand.ExecuteAsync(null));
        var page = Assert.IsType<SnoozedViewModel>(shell.Overlay);
        var row = Assert.Single(page.Items);
        UiHarness.Pump();
        UiHarness.Capture(window, "snoozed-page");
        UiHarness.Run(() => page.LoadAsync(CancellationToken.None));
        Assert.Same(row, Assert.Single(page.Items));

        UiHarness.Run(() => page.BringBackCommand.ExecuteAsync(row));
        Assert.True(page.IsEmpty);
        UiHarness.WaitUntil(() => mailbox.Messages.Any(m => m.Summary.Subject == subject), "message back");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_snooze_only_if_nobody_replies_reminds_or_stays_quiet(bool replied)
    {
        using var harness = new UiHarness("fr", AppTheme.Dark);
        harness.Server["INBOX"].Add("Sam", "sam@example.org", "Devis en attente", "Je reviens vers vous.", UiHarness.Now.AddMinutes(40), seen: true, messageId: "<quote-1@example.org>");
        var account = UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Summary.Subject == "Devis en attente");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");

        var snoozing = shell.SnoozeCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ScheduleSendViewModel, "snooze dialog");
        var dialog = (ScheduleSendViewModel)shell.Overlay!;
        UiHarness.Pump();
        var box = UiHarness.Find<CheckBox>(window, "UnlessRepliedBox");
        Assert.True(box.IsVisible);
        box.IsChecked = true;
        Assert.True(dialog.UnlessReplied);
        UiHarness.Pump();
        UiHarness.Capture(window, "snooze-dialog-unless-replied");
        dialog.SelectCommand.Execute(dialog.Options.Single(o => o.Key == "tomorrowMorning"));
        dialog.ConfirmCommand.Execute(null);
        UiHarness.Run(() => snoozing);
        Assert.DoesNotContain(mailbox.Messages, m => m.Summary.Subject == "Devis en attente");

        // The page of snoozed messages says the condition.
        UiHarness.Run(() => shell.OpenSnoozedCommand.ExecuteAsync(null));
        var page = Assert.IsType<SnoozedViewModel>(shell.Overlay);
        Assert.Contains(page.Items, r => r.BackText.Contains(harness.Localizer.Format("snooze.backAt.unlessReplied", ("when", string.Empty)).Split(',')[^1].Trim(), StringComparison.Ordinal));
        UiHarness.Pump();
        UiHarness.Capture(window, "snoozed-list-unless-replied");
        ((IOverlayPage)page).RequestClose();

        if (replied)
        {
            harness.Server["INBOX"].Add("Sam", "sam@example.org", "Re: Devis en attente", "Voici le devis.", harness.Time.GetUtcNow().AddHours(2), inReplyTo: "<quote-1@example.org>");
            UiHarness.Run(() => harness.Sync.ExecuteAsync(account.Id, null, CancellationToken.None));
        }

        harness.Time.Advance(TimeSpan.FromDays(1.5));
        UiHarness.Run(() => shell.WakeSnoozedAsync(CancellationToken.None));
        harness.WaitForServer();
        UiHarness.WaitUntil(() => shell.SnoozedCount == 0, "snooze over");
        var seen = harness.Server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Devis en attente").Message.Flags.HasFlag(MessageMarks.Seen);
        // Answered: back as it was, read, with a word in the status bar; otherwise unread, to stand out.
        Assert.Equal(replied, seen);
        Assert.Equal(harness.Localizer.Plural(replied ? "snooze.answered" : "snooze.back", 1), shell.StatusMessage);
        window.Close();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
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

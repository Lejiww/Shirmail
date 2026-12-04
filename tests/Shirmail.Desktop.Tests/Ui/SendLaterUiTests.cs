// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>"Send later": ready-made times, the dialog, the scheduled draft in the Outbox, leaving on time.</summary>
public sealed class SendLaterUiTests
{
    [Fact]
    public void Ready_made_times_follow_the_clock_and_the_calendar()
    {
        // Friday 10:00: in three hours, tomorrow morning and afternoon, Monday morning.
        var friday = new DateTime(2026, 10, 30, 10, 0, 0, DateTimeKind.Local);
        Assert.Equal(
            [
                ("laterToday", friday.AddHours(3)),
                ("tomorrowMorning", new DateTime(2026, 10, 31, 8, 0, 0)),
                ("tomorrowAfternoon", new DateTime(2026, 10, 31, 14, 0, 0)),
                ("mondayMorning", new DateTime(2026, 11, 2, 8, 0, 0)),
            ],
            ScheduleSendViewModel.Presets(friday).Select(p => (p.Key, p.Time)));

        // Sunday 22:10: too late for today, and tomorrow already is Monday.
        var sunday = new DateTime(2026, 11, 1, 22, 10, 0, DateTimeKind.Local);
        Assert.Equal(["tomorrowMorning", "tomorrowAfternoon"], ScheduleSendViewModel.Presets(sunday).Select(p => p.Key));

        // 10:07 rounds up to the next quarter: 13:15.
        Assert.Equal(new DateTime(2026, 10, 30, 13, 15, 0), ScheduleSendViewModel.Presets(friday.AddMinutes(7))[0].Time);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void A_message_is_scheduled_waits_in_the_outbox_and_can_leave_at_once(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        var composeWindow = Assert.Single(shell.ComposeWindows);
        var compose = composeWindow.Compose;
        var editor = Assert.Single(window.ChildWindows);
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";
        compose.To = "ada@example.org";
        compose.Subject = "Planning";
        compose.Body = "Hello";
        Assert.True(UiHarness.Find<Button>(editor, "ScheduleSendButton").IsVisible);

        var scheduling = compose.ScheduleSendCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => composeWindow.Dialog is not null, "send later dialog");
        var dialog = Assert.IsType<ScheduleSendViewModel>(composeWindow.Dialog);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Border>(editor, "ScheduleCard").IsVisible);
        Assert.Contains(dialog.Options, o => o.Key == "tomorrowMorning" && o.IsSelected);
        Assert.False(string.IsNullOrEmpty(UiHarness.Find<TextBlock>(editor, "ScheduleSummaryText").Text));
        UiHarness.Capture(editor, $"send-later-dialog-{suffix}");

        dialog.ChooseCustomCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Grid>(editor, "CustomTimeFields").IsVisible);
        UiHarness.Capture(editor, $"send-later-custom-{suffix}");

        var chosen = dialog.Options.First(o => o.Key == "tomorrowMorning");
        dialog.SelectCommand.Execute(chosen);
        dialog.ConfirmCommand.Execute(null);
        UiHarness.Run(() => scheduling);

        Assert.Empty(shell.ComposeWindows);
        Assert.Empty(harness.Smtp.Sent);
        var account = shell.Mailbox!.Account;
        var draft = Assert.Single(UiHarness.Run(() => harness.Composer.ListAsync(account.Id, CancellationToken.None)));
        Assert.Equal(chosen.LocalTime, draft.ScheduledAt!.Value.ToLocalTime().DateTime);

        // Not due yet: nothing leaves.
        UiHarness.Run(() => shell.SendScheduledAsync(CancellationToken.None));
        Assert.Empty(harness.Smtp.Sent);

        var unsent = shell.Mailbox.Unsent;
        UiHarness.Run(() => unsent.RefreshAsync(CancellationToken.None));
        var item = Assert.Single(unsent.Items);
        Assert.Equal(UnsentKind.Scheduled, item.Kind);
        Assert.True(item.CanSendNow);
        Assert.True(item.CanEdit);
        UiHarness.Run(() => shell.Mailbox.OpenUnsentCommand.ExecuteAsync(null));
        UiHarness.Capture(window, $"send-later-outbox-{suffix}");

        UiHarness.Run(() => unsent.SendNowCommand.ExecuteAsync(item));
        Assert.Single(harness.Smtp.Sent);
        Assert.Empty(UiHarness.Run(() => harness.Composer.ListAsync(account.Id, CancellationToken.None)));
        window.Close();
    }

    [AvaloniaFact]
    public void A_scheduled_draft_leaves_once_its_time_has_come_unless_it_is_open()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var account = shell.Mailbox!.Account;
        var due = UiHarness.Run(() => harness.Composer.SaveAsync(
            harness.Composer.CreateNew(account) with { To = "ada@example.org", Subject = "Due", Body = "Hi", ScheduledAt = UiHarness.Now.AddMinutes(-2) },
            CancellationToken.None));

        // Open in an editor: it waits, and the editor says when it was meant to leave.
        shell.OpenCompose(due, ComposeKind.Draft);
        UiHarness.Pump();
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        Assert.True(compose.IsScheduled);
        Assert.True(UiHarness.Find<Border>(Assert.Single(window.ChildWindows), "ScheduledNote").IsVisible);
        UiHarness.Capture(Assert.Single(window.ChildWindows), "send-later-scheduled-draft");
        UiHarness.Run(() => shell.SendScheduledAsync(CancellationToken.None));
        Assert.Empty(harness.Smtp.Sent);

        UiHarness.Run(() => compose.CloseCommand.ExecuteAsync(null));
        UiHarness.Run(() => shell.SendScheduledAsync(CancellationToken.None));
        Assert.Single(harness.Smtp.Sent);
        Assert.Contains("scheduled message", shell.StatusMessage, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void A_time_already_past_is_refused_with_a_clear_message()
    {
        using var harness = new UiHarness();
        var now = new DateTime(2026, 10, 30, 10, 0, 0, DateTimeKind.Local);
        var dialog = new ScheduleSendViewModel(harness.Localizer, now);
        dialog.ChooseCustomCommand.Execute(null);
        dialog.CustomDate = now.Date;
        dialog.CustomTime = TimeSpan.FromHours(9);

        Assert.True(dialog.HasError);
        Assert.Equal("This time has already passed. Choose a later one.", dialog.ErrorText);
        dialog.ConfirmCommand.Execute(null);
        Assert.False(dialog.Answer.IsCompleted);

        dialog.CustomTime = TimeSpan.FromHours(11);
        Assert.False(dialog.HasError);
        dialog.ConfirmCommand.Execute(null);
        Assert.Equal(now.Date.AddHours(11), dialog.Answer.Result!.Value.ToLocalTime().DateTime);
    }
}

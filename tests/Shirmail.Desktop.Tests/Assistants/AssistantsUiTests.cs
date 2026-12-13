// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.Tests.Ui;
using Shirmail.Desktop.ViewModels;
using Shirmail.Mcp;

namespace Shirmail.Desktop.Tests.Assistants;

/// <summary>The Assistants settings, and the questions Shirmail asks before an assistant sends or deletes for good.</summary>
public sealed class AssistantsUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_settings_turn_assistants_on_choose_their_access_and_show_how_to_connect_one(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        settings.Show(SettingsSection.Assistants);
        UiHarness.Run(() => Task.Delay(200));
        UiHarness.Pump();

        Assert.False(harness.Session.Current.AssistantsEnabled);
        Assert.Equal(harness.Localizer["settings.assistants.status.Off"], UiHarness.Find<TextBlock>(window, "AssistantStatus").Text);
        Assert.False(UiHarness.Find<ComboBox>(window, "AssistantAccessBox").IsEffectivelyEnabled);

        UiHarness.Find<ToggleSwitch>(window, "AssistantsEnabledBox").IsChecked = true;
        UiHarness.Pump();
        Assert.True(harness.Session.Current.AssistantsEnabled);
        Assert.Equal(AssistantAccess.Organize, settings.SelectedAssistantAccess!.Value);
        Assert.False(UiHarness.Find<StackPanel>(window, "AssistantConfirmRow").IsVisible);
        Assert.Equal(harness.Localizer["settings.assistants.status.Waiting"], settings.AssistantStatusText);

        settings.SelectedAssistantAccess = settings.AssistantAccessOptions.Single(o => o.Value == AssistantAccess.Full);
        UiHarness.Pump();
        Assert.Equal(AssistantAccess.Full, harness.Session.Current.AssistantAccess);
        Assert.True(UiHarness.Find<StackPanel>(window, "AssistantConfirmRow").IsVisible);
        Assert.Equal(harness.Localizer["settings.assistants.access.Full.text"], UiHarness.Find<TextBlock>(window, "AssistantAccessText").Text);

        Assert.Equal($"\"{UiHarness.AssistantProgram}\" mcp", UiHarness.Find<SelectableTextBlock>(window, "AssistantCommand").Text);
        var config = JsonNode.Parse(settings.AssistantConfigText)!;
        Assert.Equal(UiHarness.AssistantProgram, (string?)config["mcpServers"]!["shirmail"]!["command"]);
        Assert.Equal("mcp", (string?)config["mcpServers"]!["shirmail"]!["args"]![0]);

        // An assistant connects and works: the activity shows it at once.
        using (harness.AssistantActivity.Connect())
        {
            harness.AssistantActivity.Record("list_accounts", ActivityOutcome.Done);
            harness.AssistantActivity.Record("send_message", ActivityOutcome.Refused);
            UiHarness.Pump();
            Assert.Equal(harness.Localizer.Plural("settings.assistants.status.Connected", 1), settings.AssistantStatusText);
            Assert.Equal(2, settings.AssistantActivityRows.Count);
            Assert.True(UiHarness.Find<ItemsControl>(window, "AssistantActivityList").IsVisible);
            UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-assistants-{theme.ToString().ToLowerInvariant()}-{language}");
        }

        UiHarness.Pump();
        Assert.Equal(harness.Localizer["settings.assistants.status.Waiting"], settings.AssistantStatusText);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Each_account_can_be_given_less_or_closed_to_assistants(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        var personal = UiHarness.Run(harness.AddAccountAsync);
        var work = UiHarness.Run(() => harness.AddAccountAsync("Hélène (work)", "helene@work.example"));
        harness.Session.Current = harness.Session.Current with { AssistantsEnabled = true, AssistantAccess = AssistantAccess.Full };
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Assistants));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.Run(() => Task.Delay(200));
        UiHarness.Pump();
        var gate = new AssistantGate(harness.Session, harness.Localizer);

        Assert.True(UiHarness.Find<StackPanel>(window, "AssistantAccountsGroup").IsEffectivelyVisible);
        Assert.Equal([personal.EmailAddress, work.EmailAddress], settings.AssistantAccounts.Select(a => a.Address).Order(StringComparer.Ordinal));
        var row = settings.AssistantAccounts.Single(a => a.Account == work.Id.Value);
        Assert.True(row.Selected!.Follows);
        Assert.Equal(4, row.Options.Count);
        Assert.Equal(AssistantAccess.Full, gate.AccessFor(work.Id.Value));

        // Closed: nothing for this account, the other keeps the general access.
        row.Selected = row.Options[^1];
        Assert.Equal(new AssistantAccountLimit(work.Id.Value, null), Assert.Single(harness.Session.Current.AssistantAccountLimits));
        Assert.Null(gate.AccessFor(work.Id.Value));
        Assert.Equal(AssistantAccess.Full, gate.AccessFor(personal.Id.Value));

        // Read only for this account.
        row.Selected = row.Options.Single(o => o is { Follows: false, Access: AssistantAccess.Read });
        Assert.Equal(AssistantAccess.Read, gate.AccessFor(work.Id.Value));
        UiHarness.Pump();
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-assistants-accounts-{theme.ToString().ToLowerInvariant()}-{language}");

        // The general access lowered: the choices follow, and the limit kept is still shown.
        settings.SelectedAssistantAccess = settings.AssistantAccessOptions.Single(o => o.Value == AssistantAccess.Organize);
        row = settings.AssistantAccounts.Single(a => a.Account == work.Id.Value);
        Assert.Equal(3, row.Options.Count);
        Assert.Equal(AssistantAccess.Read, row.Selected!.Access);
        Assert.Equal(AssistantAccess.Organize, gate.AccessFor(personal.Id.Value));

        // Back to the general access: the limit is gone.
        row.Selected = row.Options[0];
        Assert.Empty(harness.Session.Current.AssistantAccountLimits);
        Assert.Equal(AssistantAccess.Organize, gate.AccessFor(work.Id.Value));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shirmail_asks_in_its_window_before_an_assistant_sends_and_the_answer_decides(bool approve)
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var gate = new AssistantGate(harness.Session, harness.Localizer) { Shell = shell };

        var answer = gate.ApproveSendAsync(new SendApproval("helene@example.org", "lea@example.org", string.Empty, string.Empty, "Lunch", "Tomorrow at noon?"), CancellationToken.None);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "question shown");
        var question = (ConfirmViewModel)shell.Overlay!;
        Assert.Equal(harness.Localizer["assistants.approve.send.title"], question.Title);
        Assert.Contains("lea@example.org", question.Message, StringComparison.Ordinal);
        Assert.Contains("Tomorrow at noon?", question.Message, StringComparison.Ordinal);
        Assert.Equal(harness.Localizer["assistants.approve.send.confirm"], question.ConfirmLabel);
        UiHarness.Pump();
        if (approve)
        {
            UiHarness.Capture(window, "assistant-approve-send");
        }

        (approve ? question.ConfirmCommand : question.CancelCommand).Execute(null);
        Assert.Equal(approve, UiHarness.Run(() => answer));
        UiHarness.WaitUntil(() => shell.Overlay is null, "question gone");
        window.Close();
    }

    [AvaloniaFact]
    public void A_question_nobody_answers_is_a_refusal_and_a_deletion_for_good_says_what_goes()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var gate = new AssistantGate(harness.Session, harness.Localizer) { Shell = shell };

        using var stop = new CancellationTokenSource();
        var answer = gate.ApproveRemovalAsync(new RemovalApproval(RemovalKind.Folder, 12, "Projects/Old"), stop.Token);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "question shown");
        var question = (ConfirmViewModel)shell.Overlay!;
        Assert.True(question.IsDestructive);
        Assert.Contains("Projects/Old", question.Message, StringComparison.Ordinal);
        Assert.Contains("12", question.Message, StringComparison.Ordinal);

        stop.Cancel();
        Assert.False(UiHarness.Run(() => answer));
        UiHarness.WaitUntil(() => shell.Overlay is null, "question closed");

        var messages = gate.ApproveRemovalAsync(new RemovalApproval(RemovalKind.Messages, 3, string.Empty), CancellationToken.None);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "second question");
        Assert.Equal(harness.Localizer.Plural("assistants.approve.messages.message", 3), ((ConfirmViewModel)shell.Overlay!).Message);
        ((ConfirmViewModel)shell.Overlay!).CancelCommand.Execute(null);
        Assert.False(UiHarness.Run(() => messages));

        // Without a window, nothing is approved.
        Assert.False(UiHarness.Run(() => new AssistantGate(harness.Session, harness.Localizer).ApproveSendAsync(new SendApproval("a", "b", "", "", "s", "b"), CancellationToken.None)));
        window.Close();
    }

    [AvaloniaFact]
    public void An_account_added_while_assistants_are_let_in_starts_closed_to_them()
    {
        using var harness = new UiHarness();
        var first = UiHarness.Run(harness.AddAccountAsync);
        harness.Session.Current = harness.Session.Current with { AssistantsEnabled = true, AssistantAccess = AssistantAccess.Full };
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        var work = UiHarness.Run(() => harness.AddAccountAsync("Hélène (work)", "helene@work.example"));
        shell.CloseNewAccountToAssistants(work.Id);

        Assert.Null(AssistantAccountLimits.For(harness.Session.Current, work.Id.Value));
        Assert.Equal(AssistantAccess.Full, AssistantAccountLimits.For(harness.Session.Current, first.Id.Value));
        Assert.Contains("closed to assistants", shell.StatusMessage, StringComparison.Ordinal);

        // Asked twice, or with assistants off, nothing more is written.
        shell.CloseNewAccountToAssistants(work.Id);
        Assert.Single(harness.Session.Current.AssistantAccountLimits);
        harness.Session.Current = harness.Session.Current with { AssistantsEnabled = false, AssistantAccountLimits = [] };
        shell.CloseNewAccountToAssistants(work.Id);
        Assert.Empty(harness.Session.Current.AssistantAccountLimits);
        window.Close();
    }
}

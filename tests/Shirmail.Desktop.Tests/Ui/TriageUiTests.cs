// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Triage: one message at a time, a key per decision, the usual actions, a summary at the end.</summary>
public sealed class TriageUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_list_is_triaged_with_one_key_per_message(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        harness.Server.Add("Archive", Shirmail.Domain.Mail.SpecialFolder.Archive);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var total = mailbox.Messages.Count;
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";

        shell.OpenTriageCommand.Execute(null);
        var triage = Assert.IsType<TriageViewModel>(shell.Overlay);
        UiHarness.Pump();
        Assert.True(triage.HasCurrent);
        Assert.True(triage.Current!.IsUnread, "unread messages come first");
        UiHarness.Capture(window, $"triage-{suffix}");

        var first = triage.Current.Subject;
        window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.None);
        UiHarness.Run(() => Task.Delay(50));
        UiHarness.Pump();
        Assert.Equal(harness.Localizer.Format("triage.last.Archive", ("subject", first)), triage.LastText);

        UiHarness.Run(() => triage.TrashCommand.ExecuteAsync(null));
        UiHarness.Run(() => triage.SnoozeCommand.ExecuteAsync(null));
        while (triage.HasCurrent)
        {
            UiHarness.Run(() => triage.SkipCommand.ExecuteAsync(null));
        }

        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "TriageDone").IsVisible);
        Assert.Contains(harness.Localizer.Plural("triage.summary.Skip", total - 3), triage.SummaryText, StringComparison.Ordinal);
        UiHarness.Capture(window, $"triage-done-{suffix}");

        triage.CloseCommand.Execute(null);
        harness.WaitForServer();
        UiHarness.WaitUntil(() => mailbox.Messages.Count == total - 3, "archived, deleted and snoozed off the list");
        Assert.Equal(1, shell.SnoozedCount);
        window.Close();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>One row per conversation; the reading pane shows its other messages, collapsed until opened.</summary>
public sealed class ConversationUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, MailboxViewModel Mailbox) Open(Func<Shirmail.Application.Preferences.UserPreferences, Shirmail.Application.Preferences.UserPreferences>? settings = null)
    {
        var harness = new UiHarness();
        if (settings is not null)
        {
            harness.Session.Current = settings(harness.Session.Current);
        }

        // Paul writes, the user answers (Sent), Paul answers again.
        var start = UiHarness.Now.AddDays(-2);
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Visite du chantier", "Pouvez-vous passer jeudi ?", start, seen: true, messageId: "v1@example.org");
        harness.Server["Sent"].Add("Hélène", "helene@example.org", "Re: Visite du chantier", "Jeudi 14 h, c'est noté.", start.AddHours(2), seen: true, messageId: "v2@example.org", inReplyTo: "v1@example.org");
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Re: Visite du chantier", "Parfait, à jeudi.", start.AddHours(3), messageId: "v3@example.org", inReplyTo: "v2@example.org");
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        return (harness, shell, window, shell.Mailbox!);
    }

    [AvaloniaFact]
    public void A_conversation_is_one_row_with_its_count_and_shows_its_other_messages()
    {
        var (harness, _, window, mailbox) = Open();
        using var _ = harness;

        var rows = mailbox.Messages.Where(m => m.Subject.Contains("Visite du chantier", StringComparison.Ordinal)).ToList();
        var row = Assert.Single(rows);
        Assert.Equal("Re: Visite du chantier", row.Subject);
        Assert.Equal("3", row.CountText);
        Assert.True(row.IsUnread);
        Assert.Equal(2, row.Keys.Count);
        Assert.Contains("3 messages", row.AccessibleName, StringComparison.Ordinal);

        mailbox.SelectedMessage = row;
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.HasEarlier, "conversation loaded");
        Assert.Equal(["Paul Martin", "Hélène"], mailbox.Reading.Earlier.Select(e => e.Sender));
        Assert.All(mailbox.Reading.Earlier, e => Assert.False(e.IsExpanded));
        Assert.False(row.IsUnread);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ItemsControl>(window, "EarlierMessages").IsVisible);

        var first = mailbox.Reading.Earlier[0];
        UiHarness.Run(() => first.ToggleCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => first.Reading is { IsLoaded: true }, "earlier message loaded");
        Assert.Equal("Pouvez-vous passer jeudi ?", first.Reading!.Body);
        UiHarness.Pump();
        UiHarness.Capture(window, "conversation");
        window.Close();
    }

    [AvaloniaFact]
    public void Deleting_a_conversation_moves_all_its_messages_of_the_folder_to_the_trash()
    {
        var (harness, shell, _, mailbox) = Open();
        using var _ = harness;
        var row = mailbox.Messages.Single(m => m.Subject == "Re: Visite du chantier");
        mailbox.SelectedMessage = row;
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "conversation loaded");
        var before = mailbox.Messages.Count;

        UiHarness.Run(() => mailbox.DeleteCommand.ExecuteAsync(null));

        Assert.Equal(before - 1, mailbox.Messages.Count);
        Assert.DoesNotContain(mailbox.Messages, m => m.Subject.Contains("Visite du chantier", StringComparison.Ordinal));

        // The move reaches the server with the next synchronization: both INBOX messages, the sent reply stays.
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.Equal(2, harness.Server["Trash"].Messages.Values.Count(m => m.Message.Subject.Contains("Visite du chantier", StringComparison.Ordinal)));
        Assert.DoesNotContain(harness.Server["INBOX"].Messages.Values, m => m.Message.Subject.Contains("Visite du chantier", StringComparison.Ordinal));
        Assert.Single(harness.Server["Sent"].Messages.Values, m => m.Message.Subject.Contains("Visite du chantier", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void Turning_conversations_off_lists_every_message()
    {
        var (harness, _, _, mailbox) = Open();
        using var _ = harness;
        Assert.Single(mailbox.Messages, m => m.Subject.Contains("Visite du chantier", StringComparison.Ordinal));

        harness.Session.Current = harness.Session.Current with { GroupConversations = false };
        UiHarness.WaitUntil(() => mailbox.Messages.Count(m => m.Subject.Contains("Visite du chantier", StringComparison.Ordinal)) == 2, "messages listed one by one");
        Assert.All(mailbox.Messages, m => Assert.False(m.HasCount));
    }
}

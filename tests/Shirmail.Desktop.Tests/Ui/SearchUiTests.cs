// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;

namespace Shirmail.Desktop.Tests.Ui;

public sealed class SearchUiTests
{
    [AvaloniaFact]
    public void Typing_in_the_header_search_shows_results_and_clearing_restores_the_folder()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        Assert.True(UiHarness.Find<TextBox>(window, "SearchBox").IsEffectivelyEnabled);

        mailbox.SearchText = "devis";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));

        Assert.True(mailbox.IsSearchActive);
        Assert.Equal("Search results", UiHarness.Find<TextBlock>(window, "ListTitle").Text);
        Assert.Equal("1 result", UiHarness.Find<TextBlock>(window, "UnreadText").Text);
        Assert.Equal("Sophie Martin", mailbox.Messages.Single().Sender);
        UiHarness.Capture(window, "search-results");

        mailbox.FilterAttachments = true;
        mailbox.SearchText = string.Empty;
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));

        // The search scheduled by typing may replace this one on a slow machine: wait for the newest.
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 3, "attachment filter applied"); // Sophie, Anne and Atelier Nord have attachments
        Assert.All(mailbox.Messages, m => Assert.True(m.HasAttachments));

        UiHarness.Run(() => mailbox.ClearSearchCommand.ExecuteAsync(null));
        Assert.False(mailbox.IsSearchActive);
        Assert.Equal(12, mailbox.Messages.Count);
        Assert.Equal("Inbox", UiHarness.Find<TextBlock>(window, "ListTitle").Text);
        window.Close();
    }

    [AvaloniaFact]
    public void A_result_opened_right_after_typing_stays_open_when_the_results_are_listed_again()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        // Typing starts a search a moment later; the results are already there and one is opened before it runs.
        mailbox.SearchText = "contrat";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        mailbox.SelectedMessage = Assert.Single(mailbox.Messages);
        var opened = mailbox.SelectedMessage.Key;
        UiHarness.Run(() => Task.Delay(Shirmail.Desktop.ViewModels.MailboxViewModel.SearchDelay * 3));
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();

        Assert.Equal(opened, mailbox.SelectedMessage?.Key);
        Assert.Equal(opened, mailbox.Reading.Message?.Key);

        // A search that no longer holds the message closes it.
        mailbox.SearchText = "devis";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        UiHarness.Pump();
        Assert.Null(mailbox.SelectedMessage);
        Assert.Null(mailbox.Reading.Message);
        window.Close();
    }

    [AvaloniaFact]
    public void Search_works_offline_from_the_local_cache()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        harness.Server.FailWith = Application.Accounts.ProbeOutcome.Unreachable;

        shell.Mailbox!.SearchText = "contrat";
        UiHarness.Run(() => shell.Mailbox.RunSearchAsync(CancellationToken.None));

        Assert.Equal(["Anne Dupont"], shell.Mailbox.Messages.Select(m => m.Sender));
        window.Close();
    }

    /// <summary>
    /// A reload of the folder started before a search (background synchronization) must not replace the
    /// results when it finishes after it: the latest request owns the list.
    /// </summary>
    [AvaloniaFact]
    public void A_late_folder_reload_never_overwrites_search_results()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        for (var i = 0; i < 3; i++)
        {
            var staleReload = mailbox.LoadFirstPageAsync(CancellationToken.None);
            mailbox.SearchText = "contrat";
            UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
            UiHarness.Run(() => staleReload);
            UiHarness.Run(() => Task.Delay(Shirmail.Desktop.ViewModels.MailboxViewModel.SearchDelay * 2));

            Assert.True(mailbox.IsSearchActive);
            Assert.Equal(["Anne Dupont"], mailbox.Messages.Select(m => m.Sender));
            UiHarness.Run(() => mailbox.ClearSearchCommand.ExecuteAsync(null));
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Fields_exclusions_and_wildcards_work_from_the_search_box()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        // Each search replaces the results of the previous one, which already make IsSearchActive true: a reload of
        // the list running meanwhile (the results refreshed against the cache) may finish after the search awaited
        // here, so the expected senders are waited for, not read at once.
        void AssertSenders(string text, params string[] expected)
        {
            mailbox.SearchText = text;
            UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
            string[] Shown() => [.. mailbox.Messages.Select(m => m.Sender).Distinct().Order()];
            UiHarness.WaitUntil(() => mailbox.IsSearchActive && Shown().SequenceEqual(expected), $"results of \"{text}\": {string.Join(", ", expected)}");
        }

        AssertSenders("from:anne", "Anne Dupont");
        AssertSenders("from:anne.dupont@example.org", "Anne Dupont");
        AssertSenders("subject:*vis", "Sophie Martin");
        AssertSenders("devis -from:anne", "Sophie Martin");
        AssertSenders("inform*", "Atelier Nord", "Contact Pro"); // "informations" in both
        UiHarness.Capture(window, "search-fields");
        AssertSenders("\"site internet\"", "Sophie Martin");
        AssertSenders("from:*zzz");
        window.Close();
    }
}

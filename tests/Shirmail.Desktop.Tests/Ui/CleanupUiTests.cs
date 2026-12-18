// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The Clean-up page: analysis, senders, unsubscribe, old mail, all on the server, every action confirmed with its count.</summary>
public sealed class CleanupUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(AppTheme theme = AppTheme.Light, string language = "en")
    {
        var harness = new UiHarness(language, theme);
        var inbox = harness.Server["INBOX"];
        for (var i = 0; i < 12; i++)
        {
            inbox.Add("Deals Daily", "offers@deals.test", $"Offer {i}", "Buy now.", UiHarness.Now.AddDays(-500 - i), seen: i % 2 == 0);
        }

        harness.Server.Lists["offers@deals.test"] = "<https://deals.test/unsubscribe/42>";
        harness.Server.Quota = new MailQuota(13L * 1024 * 1024 * 1024, 15L * 1024 * 1024 * 1024);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static T Confirmed<T>(ShellViewModel shell, Task<T> pending)
    {
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel || pending.IsCompleted, "confirmation");
        if (shell.Overlay is ConfirmViewModel confirm)
        {
            confirm.ConfirmCommand.Execute(null);
        }

        return UiHarness.Run(() => pending);
    }

    private static void Confirmed(ShellViewModel shell, Task pending) => Confirmed(shell, pending.ContinueWith(_ => 0, TaskScheduler.Default));

    [AvaloniaFact]
    public void Choosing_another_account_stops_the_analysis_of_the_previous_one()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(() => harness.AddAccountAsync("Bob", "bob@example.org"));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        Assert.True(page.HasSeveralAccounts, "both accounts offered");
        harness.Server.DigestGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var analysis = page.AnalyseCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => page.IsWorking, "analysis running");
        page.SelectedAccount = page.Accounts.Single(a => a.Id != page.SelectedAccount.Id);
        harness.Server.DigestGate.SetResult();
        UiHarness.Run(() => analysis);

        Assert.False(page.IsWorking);
        Assert.Null(page.Analysis);
        Assert.Empty(page.Senders);
        Assert.Equal(string.Empty, page.ResultText);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_mailbox_is_analysed_and_a_sender_cleared_in_one_go(AppTheme theme, string language)
    {
        var (harness, shell, window) = Open(theme, language);
        using var _ = harness;
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";
        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        UiHarness.Pump();
        Assert.True(page.HasQuota);
        Assert.True(page.IsQuotaHigh);

        // The view model gives the share used; the view turns it into the bar's length (320 for a full mailbox).
        Assert.Equal(page.QuotaRatio * 320, UiHarness.Find<Border>(window, "QuotaBar").Width, 3);
        Assert.True(UiHarness.Find<StackPanel>(window, "AnalysisInvite").IsVisible);
        UiHarness.Capture(window, $"cleanup-start-{suffix}");

        UiHarness.Run(() => page.AnalyseCommand.ExecuteAsync(null));
        UiHarness.Pump();
        var deals = page.Senders[0];
        Assert.Equal("offers@deals.test", deals.Address);
        Assert.True(deals.IsList);
        Assert.Equal(12, deals.Stats.Count);
        UiHarness.Capture(window, $"cleanup-senders-{suffix}");

        page.ShowTabCommand.Execute(CleanupTab.Report);
        UiHarness.Pump();
        Assert.False(string.IsNullOrEmpty(page.ReportSummary));
        UiHarness.Capture(window, $"cleanup-report-{suffix}");
        page.ShowTabCommand.Execute(CleanupTab.Senders);

        Confirmed(shell, page.TrashSenderCommand.ExecuteAsync(deals));
        Assert.Same(page, shell.Overlay);
        Assert.True(deals.IsDone);
        Assert.Equal(harness.Localizer.Plural("cleanup.done.Trash", 12), deals.StatusText);
        Assert.Equal(12, harness.Server["Trash"].Messages.Count);
        Assert.DoesNotContain(harness.Server["INBOX"].Messages.Values, m => m.Message.From?.Address == "offers@deals.test");
        window.Close();
    }

    [AvaloniaFact]
    public void Clearing_a_sender_leaves_an_address_that_only_contains_it()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.Server["INBOX"].Add("VIP Deals", "vip-offers@deals.test", "Members only", "Hello.", UiHarness.Now.AddDays(-3));
        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        UiHarness.Run(() => page.AnalyseCommand.ExecuteAsync(null));

        Confirmed(shell, page.TrashSenderCommand.ExecuteAsync(page.Senders.Single(s => s.Address == "offers@deals.test")));

        Assert.Equal(12, harness.Server["Trash"].Messages.Count);
        Assert.Contains(harness.Server["INBOX"].Messages.Values, m => m.Message.From?.Address == "vip-offers@deals.test");
        window.Close();
    }

    [AvaloniaFact]
    public void Every_sender_analysed_is_searched_and_sorted_not_only_the_first_rows()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var inbox = harness.Server["INBOX"];
        for (var i = 0; i < CleanupViewModel.SendersShown + 20; i++)
        {
            inbox.Add($"Letter {i}", $"letter{i}@news.test", "Issue", "Read.", UiHarness.Now.AddDays(-i % 30), seen: true);
            inbox.Add($"Letter {i}", $"letter{i}@news.test", "Issue", "Read.", UiHarness.Now.AddDays(-i % 30), seen: true);
        }

        // Five messages only, but the largest ones, and all unread.
        for (var i = 0; i < 5; i++)
        {
            inbox.Add("Big Files", "big@files.test", "Scans", new string('x', 200_000), UiHarness.Now.AddDays(-1));
        }

        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        UiHarness.Run(() => page.AnalyseCommand.ExecuteAsync(null));
        UiHarness.Pump();

        Assert.Equal(CleanupViewModel.SendersShown, page.Senders.Count);
        Assert.True(page.HasMoreSenders);
        Assert.True(UiHarness.Find<TextBlock>(window, "MoreSenders").IsVisible);

        page.SelectedSenderSort = page.SenderSorts.Single(s => s.Value == SenderSort.Size);
        Assert.Equal("big@files.test", page.Senders[0].Address);
        page.SelectedSenderSort = page.SenderSorts.Single(s => s.Value == SenderSort.Unread);
        Assert.Equal("offers@deals.test", page.Senders[0].Address);

        // A sender beyond the rows shown is found by the search.
        page.SelectedSenderSort = page.SenderSorts.Single(s => s.Value == SenderSort.Count);
        page.SenderSearch = $"letter{CleanupViewModel.SendersShown + 19}@";
        Assert.Equal($"letter{CleanupViewModel.SendersShown + 19}@news.test", Assert.Single(page.Senders).Address);
        Assert.False(page.HasMoreSenders);
        window.Close();
    }

    [AvaloniaFact]
    public void Old_and_large_mail_each_show_their_own_choice_for_starred_messages()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);

        page.KeepStarred = false;
        Assert.True(page.LargeKeepStarred, "unticked on Old mail, still kept on Large mail");
        page.ShowTabCommand.Execute(CleanupTab.Large);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<CheckBox>(window, "LargeKeepStarred").IsVisible);
        Assert.True(UiHarness.Find<CheckBox>(window, "LargeKeepStarred").IsChecked);
        window.Close();
    }

    [AvaloniaFact]
    public void Actions_on_several_senders_are_queued_one_after_the_other_without_holding_the_page()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        for (var i = 0; i < 3; i++)
        {
            harness.Server["INBOX"].Add("Paper News", "news@paper.test", $"Issue {i}", "Read.", UiHarness.Now.AddDays(-10 - i), seen: false);
        }

        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        // As on a phone: the action chosen in its list, Apply confirms it.
        page.AsksBeforeSenderActions = false;
        UiHarness.Run(() => page.AnalyseCommand.ExecuteAsync(null));
        var deals = page.Senders.Single(s => s.Address == "offers@deals.test");
        var news = page.Senders.Single(s => s.Address == "news@paper.test");

        var first = page.TrashSenderCommand.ExecuteAsync(deals);
        Assert.False(deals.CanAct);
        Assert.True(page.MarkSenderReadCommand.CanExecute(news), "the next action is chosen at once");
        var second = page.MarkSenderReadCommand.ExecuteAsync(news);
        Assert.False(page.IsWorking);
        Assert.Same(page, shell.Overlay);
        UiHarness.Run(() => Task.WhenAll(first, second));

        Assert.True(deals.IsDone);
        Assert.Equal(harness.Localizer.Plural("cleanup.done.Trash", 12), deals.StatusText);
        Assert.Equal(12, harness.Server["Trash"].Messages.Count);
        Assert.True(news.CanAct, "marking read leaves the sender's other actions");
        Assert.Equal(harness.Localizer.Plural("cleanup.done.MarkRead", 3), news.StatusText);
        Assert.All(harness.Server["INBOX"].Messages.Values.Where(m => m.Message.From?.Address == "news@paper.test"), m => Assert.True(m.Message.Flags.HasFlag(Shirmail.Domain.Mail.MessageMarks.Seen)));
        window.Close();
    }

    [AvaloniaFact]
    public void A_mailing_list_is_left_in_one_click_after_confirmation()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        UiHarness.Run(() => page.AnalyseCommand.ExecuteAsync(null));
        var deals = page.Senders.Single(s => s.Address == "offers@deals.test");

        Confirmed(shell, page.UnsubscribeCommand.ExecuteAsync(deals));
        Assert.Equal(["https://deals.test/unsubscribe/42"], harness.OneClick.Requests.Select(u => u.ToString()));
        Assert.Equal(harness.Localizer["cleanup.unsubscribe.done"], deals.StatusText);
        window.Close();
    }

    [AvaloniaFact]
    public void Old_mail_is_counted_on_the_server_then_marked_read_starred_spared()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        page.ShowTabCommand.Execute(CleanupTab.OldMail);
        page.SelectedAge = page.Ages.Single(a => a.Value == 12);
        UiHarness.Run(() => page.FindOldCommand.ExecuteAsync(null));
        Assert.Equal(12, page.OldCount);
        UiHarness.Pump();
        UiHarness.Capture(window, "cleanup-old-mail");

        Confirmed(shell, page.OldMarkReadCommand.ExecuteAsync(null));
        Assert.All(harness.Server["INBOX"].Messages.Values.Where(m => m.Message.From?.Address == "offers@deals.test"), m => Assert.True(m.Message.Flags.HasFlag(Shirmail.Domain.Mail.MessageMarks.Seen)));
        Assert.Equal(harness.Localizer.Plural("cleanup.done.MarkRead", 12), page.ResultText);
        window.Close();
    }

    [AvaloniaFact]
    public void The_result_of_a_section_is_not_shown_in_another()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenCleanupCommand.ExecuteAsync(null));
        var page = Assert.IsType<CleanupViewModel>(shell.Overlay);
        page.ShowTabCommand.Execute(CleanupTab.OldMail);
        // The messages are less than two years old: nothing is older than the longest age offered.
        page.SelectedAge = page.Ages.MaxBy(a => a.Value)!;
        UiHarness.Run(() => page.FindOldCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["cleanup.nothing"], page.ResultText);

        page.ShowTabCommand.Execute(CleanupTab.Large);
        Assert.Equal(string.Empty, page.ResultText);
        window.Close();
    }

    [AvaloniaFact]
    public void Every_match_of_a_search_goes_to_the_trash_at_once()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        mailbox.SearchText = "offer";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        Assert.True(mailbox.CanActOnAllMatches);

        Confirmed(shell, mailbox.TrashAllMatchesCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer.Plural("cleanup.done.Trash", 12), mailbox.ServerSearchText);
        Assert.Equal(12, harness.Server["Trash"].Messages.Count);
        Assert.Empty(mailbox.Messages);
        window.Close();
    }
}

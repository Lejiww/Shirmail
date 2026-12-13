// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The Stacks page: the messages on this device grouped, the newest stack first, with its card and actions.</summary>
public sealed class StacksUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(string language = "en", AppTheme theme = AppTheme.Light)
    {
        var harness = new UiHarness(language, theme);
        var inbox = harness.Server["INBOX"];
        var now = UiHarness.Now;
        inbox.Add("The Weekly Digest", "digest@weekly.example", "Five stories worth your time", "A calmer inbox, better focus.", now.AddHours(-30), kind: MailKind.Newsletter, listId: "<digest.weekly.example>");
        foreach (var week in new[] { 1, 2, 4, 5, 6, 8, 9, 11 })
        {
            inbox.Add("The Weekly Digest", "digest@weekly.example", $"Stories of week {week}", "Last picks.", now.AddDays(-7 * week - 1), kind: MailKind.Newsletter, listId: "<digest.weekly.example>", seen: true);
        }
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static StacksViewModel ShowStacks(ShellViewModel shell)
    {
        UiHarness.Run(() => shell.ShowStacksCommand.ExecuteAsync(null));
        var page = shell.StacksPage!;
        UiHarness.WaitUntil(() => page.HasLoaded && !page.IsLoading, "stacks grouped");
        UiHarness.Pump();
        return page;
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void The_stack_with_the_newest_message_comes_first_and_its_card_opens(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme: theme);
        using var _ = harness;
        var page = ShowStacks(shell);

        Assert.True(UiHarness.Find<Views.StacksView>(window, "StacksPageView").IsEffectivelyVisible);
        Assert.False(UiHarness.Find<Grid>(window, "ContentGrid").IsVisible);
        Assert.Contains("selected", UiHarness.Find<Button>(window, "StacksNavButton").Classes);
        Assert.NotEmpty(page.Stacks);
        var latest = page.Stacks.Select(s => s.Stack.Latest.Message.Date).ToList();
        Assert.Equal(latest.OrderByDescending(d => d), latest);
        Assert.Equal(page.Stacks.Count, page.Stacks.Select(s => s.Stack.Key).Distinct().Count());

        // The notice says the page groups what is on this device.
        Assert.True(UiHarness.Find<Border>(window, "CoverageNotice").IsEffectivelyVisible);
        Assert.Contains("downloaded", page.CoverageText, StringComparison.Ordinal);
        Assert.True(UiHarness.Find<Button>(window, "DownloadSettingsLink").IsEffectivelyVisible);

        var digest = page.Stacks.First(s => s.Stack.Key == "digest@weekly.example");
        page.SelectedStack = digest;
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ScrollViewer>(window, "StackCardScroller").IsEffectivelyVisible);
        Assert.Equal("The Weekly Digest", UiHarness.Find<SelectableTextBlock>(window, "StackTitle").Text);
        Assert.Equal("9", digest.MessagesStat);
        UiHarness.WaitUntil(() => digest.HasDetails, "the card lists the messages of the stack");
        Assert.Equal(9, digest.Messages.Count);
        Assert.Equal(9, digest.Stack.Weekly.Count(w => w > 0));
        Assert.True(UiHarness.Find<Button>(window, "StackWriteTo").IsEffectivelyVisible);
        // The main actions are buttons; the others wait in the More menu.
        Assert.True(UiHarness.Find<Button>(window, "StackMarkRead").IsEffectivelyVisible);
        Assert.True(UiHarness.Find<Button>(window, "StackArchive").IsEffectivelyVisible);
        var more = UiHarness.Find<Button>(window, "StackMore");
        Assert.True(more.IsEffectivelyVisible);
        var menu = Assert.IsType<MenuFlyout>(more.Flyout).Items.OfType<MenuItem>().ToDictionary(i => i.Name!);
        Assert.Equal(["StackPin", "StackUnpin", "StackCreateRule", "StackCreateRuleFor", "StackCleanup", "StackDelete"], menu.Keys);
        more.Flyout!.ShowAt(more);
        UiHarness.Pump();
        Assert.True(menu["StackPin"].IsVisible && !menu["StackUnpin"].IsVisible);
        Assert.True(menu["StackCleanup"].IsVisible, "a newsletter leads to Clean-up");
        Assert.True(menu["StackCreateRule"].IsVisible);
        Assert.False(menu["StackCreateRuleFor"].IsVisible, "one account received it: no account to pick");
        Assert.Same(page.DeleteAllCommand, menu["StackDelete"].Command);
        more.Flyout.Hide();
        UiHarness.Pump();
        UiHarness.Capture(window, $"stacks-sender-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaFact]
    public void By_kind_newsletters_have_their_own_stack_with_their_senders()
    {
        var (harness, shell, window) = Open(theme: AppTheme.Dark);
        using var _ = harness;
        var page = ShowStacks(shell);

        page.SelectedGrouping = page.GroupingOptions.First(o => o.Value == StackGrouping.Kind);
        UiHarness.WaitUntil(() => page.Stacks.Any(s => s.Stack.Grouping == StackGrouping.Kind), "the stacks are grouped by kind");
        var newsletters = Assert.Single(page.Stacks, s => s.Stack.Kind == MailKind.Newsletter);
        Assert.Equal("Newsletters", newsletters.Title);
        Assert.Equal(StackGrouping.Kind, harness.Session.Current.StacksGrouping);
        page.SelectedStack = newsletters;
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        UiHarness.Pump();
        Assert.Equal("digest@weekly.example", Assert.Single(newsletters.Senders).Address);
        Assert.False(UiHarness.Find<Button>(window, "StackWriteTo").IsVisible);
        UiHarness.Capture(window, "stacks-kind-dark");

        // A sender of the stack leads to its own stack.
        page.ShowSenderCommand.Execute(newsletters.Senders[0]);
        UiHarness.WaitUntil(() => page.SelectedStack?.Stack.Grouping == StackGrouping.Sender, "the sender's own stack opens");
        Assert.Equal(StackGrouping.Sender, page.SelectedGrouping!.Value);
        Assert.Equal("digest@weekly.example", page.SelectedStack?.Stack.Key);
        window.Close();
    }

    [AvaloniaFact]
    public void A_pinned_stack_stays_on_top_and_is_remembered()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = ShowStacks(shell);
        var last = page.Stacks[^1];

        page.TogglePinCommand.Execute(last);
        UiHarness.Pump();
        Assert.Equal(last.Stack.Key, page.Stacks[0].Stack.Key);
        Assert.True(page.Stacks[0].IsPinned);
        Assert.Contains(last.Stack.PinKey, harness.Session.Current.PinnedStacks);

        page.TogglePinCommand.Execute(page.Stacks[0]);
        UiHarness.Pump();
        Assert.Empty(harness.Session.Current.PinnedStacks);
        window.Close();
    }

    [AvaloniaFact]
    public void A_message_of_a_stack_opens_in_the_mail_view_and_the_settings_link_leads_to_downloads()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = ShowStacks(shell);
        var digest = page.Stacks.First(s => s.Stack.Key == "digest@weekly.example");
        page.SelectedStack = digest;
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        UiHarness.Pump();

        UiHarness.Run(() => page.OpenDownloadSettingsCommand.ExecuteAsync(null));
        UiHarness.Pump();
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        Assert.Equal(SettingsSection.Downloads, settings.SelectedSection?.Section);
        shell.Overlay = null;
        UiHarness.Pump();

        // A rule for the sender: the Rules page, a new rule from this address.
        Assert.True(page.CanCreateRule);
        UiHarness.Run(() => page.CreateRuleCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.IsType<RulesViewModel>(shell.Overlay);
        shell.Overlay = null;
        UiHarness.Pump();

        UiHarness.Run(() => page.OpenMessageCommand.ExecuteAsync(digest.Messages[0]));
        UiHarness.Pump();
        Assert.False(shell.IsStacksShown);
        Assert.True(shell.IsMailShown);
        Assert.Equal("Five stories worth your time", shell.Mailbox!.SelectedMessage?.Summary.Subject);
        window.Close();
    }

    [AvaloniaFact]
    public void The_page_reads_in_french()
    {
        var (harness, shell, window) = Open("fr");
        using var _ = harness;
        var page = ShowStacks(shell);
        page.SelectedStack = page.Stacks[0];
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        UiHarness.Pump();
        Assert.Equal("Piles", UiHarness.Find<TextBlock>(window, "StacksTitle").Text);
        Assert.Contains("téléchargés", page.CoverageText, StringComparison.Ordinal);
        UiHarness.Capture(window, "stacks-sender-light-fr");
        window.Close();
    }

    [AvaloniaFact]
    public void Deleting_a_stack_keeps_its_starred_messages_unless_asked_and_says_what_goes_to_the_trash()
    {
        var harness = new UiHarness();
        using var _ = harness;
        var inbox = harness.Server["INBOX"];
        var now = UiHarness.Now;
        for (var i = 1; i <= 3; i++)
        {
            inbox.Add("Mega Deals", "offers@deals.example.com", $"Flash sale #{i}", "Limited offer.", now.AddDays(-i), seen: true);
        }

        inbox.Add("Mega Deals", "offers@deals.example.com", "Your receipt", "Keep this one.", now.AddDays(-5), seen: true, flagged: true);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var page = ShowStacks(shell);
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "offers@deals.example.com");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        Assert.Equal(4, page.SelectedStack.Stack.Count);

        // Refused, nothing moves.
        var pending = page.DeleteAllCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        var dialog = (ConfirmViewModel)shell.Overlay!;
        Assert.True(dialog.IsDestructive);
        Assert.Contains("3 messages go to the Trash", dialog.Message, StringComparison.Ordinal);
        Assert.Contains("The starred message is kept", dialog.Message, StringComparison.Ordinal);
        // The starred message is kept unless the box is cleared, and the text follows the box.
        var keep = UiHarness.Find<CheckBox>(window, "ConfirmOption");
        Assert.True(keep.IsEffectivelyVisible);
        Assert.True(keep.IsChecked);
        Assert.Equal("Keep starred messages", keep.Content);
        UiHarness.Capture(window, "stacks-delete-confirm");
        keep.IsChecked = false;
        UiHarness.Pump();
        Assert.Contains("4 messages go to the Trash", dialog.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("kept", dialog.Message, StringComparison.Ordinal);
        keep.IsChecked = true;
        UiHarness.Pump();
        Assert.Contains("3 messages go to the Trash", dialog.Message, StringComparison.Ordinal);
        dialog.CancelCommand.Execute(null);
        UiHarness.Run(() => pending);
        harness.WaitForServer();
        Assert.DoesNotContain(harness.Server["Trash"].Messages.Values, m => m.Message.From?.Address == "offers@deals.example.com");

        // Confirmed, the three go to the Trash and the starred one stays where it was.
        pending = page.DeleteAllCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
        harness.WaitForServer();
        Assert.Equal(3, harness.Server["Trash"].Messages.Values.Count(m => m.Message.From?.Address == "offers@deals.example.com"));
        Assert.Equal("Your receipt", Assert.Single(inbox.Messages.Values, m => m.Message.From?.Address == "offers@deals.example.com").Message.Subject);
        UiHarness.WaitUntil(() => page.HasLoaded && !page.IsLoading, "stacks grouped again");
        Assert.Equal(1, page.Stacks.Single(s => s.Stack.Key == "offers@deals.example.com").Stack.Count);

        // Asked again, there is only the starred message left: with the box checked nothing is deleted.
        page.SelectedStack = page.Stacks.Single(s => s.Stack.Key == "offers@deals.example.com");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        pending = page.DeleteAllCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        dialog = (ConfirmViewModel)shell.Overlay!;
        Assert.True(dialog.HasOption);
        dialog.ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
        harness.WaitForServer();
        Assert.Single(inbox.Messages.Values, m => m.Message.From?.Address == "offers@deals.example.com");

        // With the box cleared, the starred message goes to the Trash with the others.
        pending = page.DeleteAllCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        dialog = (ConfirmViewModel)shell.Overlay!;
        dialog.OptionChecked = false;
        Assert.Contains("1 message goes to the Trash", dialog.Message, StringComparison.Ordinal);
        dialog.ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
        harness.WaitForServer();
        Assert.DoesNotContain(inbox.Messages.Values, m => m.Message.From?.Address == "offers@deals.example.com");
        Assert.Equal(4, harness.Server["Trash"].Messages.Values.Count(m => m.Message.From?.Address == "offers@deals.example.com"));
        window.Close();
    }

    [AvaloniaFact]
    public void A_large_stack_opens_on_its_newest_messages_and_can_be_listed_whole_before_acting()
    {
        var harness = new UiHarness();
        using var _ = harness;
        var inbox = harness.Server["INBOX"];
        for (var i = 0; i < 450; i++)
        {
            inbox.Add("Mega Deals", "offers@deals.example.com", $"Flash sale #{i}", "Limited offer.", UiHarness.Now.AddHours(-i - 1), seen: true);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var page = ShowStacks(shell);
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "offers@deals.example.com");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        var stack = page.SelectedStack!;
        UiHarness.Pump();

        Assert.Equal(450, stack.Stack.Count);
        Assert.Equal(200, stack.Messages.Count);
        Assert.Equal("And 250 more messages.", UiHarness.Find<TextBlock>(window, "StackMoreMessages").Text);
        var all = UiHarness.Find<Button>(window, "StackShowAllMessages");
        Assert.True(all.IsEffectivelyVisible);
        Assert.Equal("Show all messages", all.Content);

        UiHarness.Run(() => page.ShowAllMessagesCommand.ExecuteAsync(null));
        UiHarness.Pump();

        Assert.Equal(450, stack.Messages.Count);
        Assert.Equal("Flash sale #449", stack.Messages[^1].Subject);
        Assert.False(stack.HasMoreMessages);
        Assert.False(all.IsEffectivelyVisible);
        // Only the rows in view are built, so a stack of thousands of messages stays light.
        var list = UiHarness.Find<ItemsControl>(window, "StackMessages");
        Assert.InRange(list.GetRealizedContainers().Count(), 1, 120);
        window.Close();
    }

    [AvaloniaFact]
    public void Clean_up_opens_on_the_sender_of_the_stack_and_on_its_account()
    {
        using var harness = new UiHarness();
        var inbox = harness.Server["INBOX"];
        inbox.Add("The Weekly Digest", "digest@weekly.example", "Five stories worth your time", "A calmer inbox.", UiHarness.Now.AddHours(-30), kind: MailKind.Newsletter, listId: "<digest.weekly.example>");
        UiHarness.Run(harness.AddAccountAsync);
        var work = UiHarness.Run(() => harness.AddAccountAsync("Bob", "bob@example.org"));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var page = ShowStacks(shell);
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "digest@weekly.example");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        var owner = page.SelectedStack!.Stack.Latest.AccountId;

        UiHarness.Run(() => page.OpenCleanupCommand.ExecuteAsync(null));
        var cleanup = Assert.IsType<CleanupViewModel>(shell.Overlay);
        UiHarness.WaitUntil(() => cleanup.Analysis is not null && !cleanup.IsWorking, "senders analysed");
        UiHarness.Pump();

        Assert.Equal(owner, cleanup.SelectedAccount.Id);
        Assert.Equal(CleanupTab.Senders, cleanup.Tab);
        Assert.Equal("digest@weekly.example", cleanup.SenderSearch);
        Assert.All(cleanup.Senders, s => Assert.Equal("digest@weekly.example", s.Address));
        Assert.NotEmpty(cleanup.Senders);
        UiHarness.Capture(window, "stacks-to-cleanup");
        window.Close();
    }

    [AvaloniaFact]
    public void After_a_group_action_the_notice_tells_what_was_done_then_what_the_server_made_of_it()
    {
        using var harness = new UiHarness();
        var inbox = harness.Server["INBOX"];
        for (var i = 1; i <= 6; i++)
        {
            inbox.Add("Mega Deals", "offers@deals.example.com", $"Flash sale #{i}", "Limited offer.", UiHarness.Now.AddDays(-i), seen: true);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var page = ShowStacks(shell);
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "offers@deals.example.com");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");

        // The server answers: the notice ends on "up to date".
        var pending = page.DeleteAllCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
        UiHarness.WaitUntil(() => shell.StatusMessage == "6 messages deleted. The server is up to date.", "the server has the change");
        Assert.Equal(6, harness.Server["Trash"].Messages.Values.Count(m => m.Message.From?.Address == "offers@deals.example.com"));
        window.Close();
    }

    [AvaloniaFact]
    public void When_the_server_cannot_be_reached_the_notice_says_the_change_waits()
    {
        using var harness = new UiHarness();
        var inbox = harness.Server["INBOX"];
        for (var i = 1; i <= 4; i++)
        {
            inbox.Add("Mega Deals", "offers@deals.example.com", $"Flash sale #{i}", "Limited offer.", UiHarness.Now.AddDays(-i), seen: true);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var page = ShowStacks(shell);
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "offers@deals.example.com");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        harness.Server.FailWith = Application.Accounts.ProbeOutcome.Unreachable;

        var pending = page.DeleteAllCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
        UiHarness.WaitUntil(() => shell.StatusMessage?.StartsWith("4 messages deleted. The server cannot be reached", StringComparison.Ordinal) == true, "the change waits for the server");
        // Nothing reached the server, and the stack is gone here: the change waits in the queue.
        Assert.Equal(4, inbox.Messages.Values.Count(m => m.Message.From?.Address == "offers@deals.example.com"));
        Assert.DoesNotContain(page.Stacks, s => s.Stack.Key == "offers@deals.example.com");
        window.Close();
    }

    [AvaloniaFact]
    public void When_the_server_refuses_the_change_the_notice_says_it_was_undone_and_the_stack_comes_back()
    {
        using var harness = new UiHarness();
        var inbox = harness.Server["INBOX"];
        for (var i = 1; i <= 4; i++)
        {
            inbox.Add("Mega Deals", "offers@deals.example.com", $"Flash sale #{i}", "Limited offer.", UiHarness.Now.AddDays(-i), seen: true);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var page = ShowStacks(shell);
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "offers@deals.example.com");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        harness.Server.RefuseWrites = true;

        var pending = page.DeleteAllCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);

        // Never "up to date": the server has nothing of it, and what was done here was undone.
        UiHarness.WaitUntil(() => shell.StatusMessage?.StartsWith("The server refused", StringComparison.Ordinal) == true, "the refusal is told");
        Assert.Contains("undone", shell.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(4, inbox.Messages.Values.Count(m => m.Message.From?.Address == "offers@deals.example.com"));
        UiHarness.WaitUntil(() => !page.IsLoading && page.Stacks.Any(s => s.Stack.Key == "offers@deals.example.com" && s.Stack.Count == 4), "the stack is back");
        window.Close();
    }

    [AvaloniaFact]
    public void A_rule_created_from_a_stack_is_written_for_the_account_that_received_it()
    {
        using var harness = new UiHarness();
        var inbox = harness.Server["INBOX"];
        inbox.Add("The Weekly Digest", "digest@weekly.example", "Five stories worth your time", "A calmer inbox.", UiHarness.Now.AddHours(-30), kind: MailKind.Newsletter, listId: "<digest.weekly.example>");
        var first = UiHarness.Run(harness.AddAccountAsync);
        var second = UiHarness.Run(() => harness.AddAccountAsync("Bob", "bob@example.org"));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => harness.Sync.ExecuteAsync(first.Id, null, CancellationToken.None));
        UiHarness.Run(() => harness.Sync.ExecuteAsync(second.Id, null, CancellationToken.None));
        var page = ShowStacks(shell);
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "digest@weekly.example");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        var stack = page.SelectedStack!;
        UiHarness.Pump();

        // Both accounts received this sender: the menu asks which one the rule is for.
        Assert.Equal(new[] { first.Id, second.Id }.OrderBy(i => i.Value), stack.Accounts.Select(a => a.Id).OrderBy(i => i.Value));
        Assert.True(stack.AsksRuleAccount);
        Assert.False(stack.CreatesRuleDirectly);
        var more = UiHarness.Find<Button>(window, "StackMore");
        var menu = Assert.IsType<MenuFlyout>(more.Flyout).Items.OfType<MenuItem>().ToDictionary(i => i.Name!);
        more.Flyout!.ShowAt(more);
        UiHarness.Pump();
        Assert.False(menu["StackCreateRule"].IsVisible);
        Assert.True(menu["StackCreateRuleFor"].IsVisible);
        Assert.Equal(2, menu["StackCreateRuleFor"].ItemCount);
        more.Flyout.Hide();

        foreach (var account in new[] { second, first })
        {
            var choice = stack.Accounts.Single(a => a.Id == account.Id);
            Assert.Equal(account.EmailAddress, choice.Address);
            choice.CreateRule.Execute(null);
            UiHarness.WaitUntil(() => shell.Overlay is RulesViewModel, "the rules of the account picked");
            var rules = (RulesViewModel)shell.Overlay!;
            Assert.Equal(account.EmailAddress, rules.AccountText);
            Assert.True(rules.IsEditing);
            rules.CloseCommand.Execute(null);
            UiHarness.Pump();
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Marking_a_stack_read_says_how_many_messages_and_what_the_server_made_of_it()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = ShowStacks(shell);
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "digest@weekly.example");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        Assert.Equal(1, page.SelectedStack!.Stack.Unread);

        UiHarness.Run(() => page.MarkAllReadCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.StatusMessage == "1 message marked as read. The server is up to date.", "the server has the change");
        UiHarness.WaitUntil(() => !page.IsLoading && page.Stacks.First(s => s.Stack.Key == "digest@weekly.example").Stack.Unread == 0, "the stack is read");

        // Asked again, nothing is left to mark: said, not claimed as done.
        page.SelectedStack = page.Stacks.First(s => s.Stack.Key == "digest@weekly.example");
        UiHarness.WaitUntil(() => page.SelectedStack is { HasDetails: true }, "the card of the stack is filled");
        UiHarness.Run(() => page.MarkAllReadCommand.ExecuteAsync(null));
        Assert.Equal("Every message of this stack is already read.", shell.StatusMessage);
        window.Close();
    }
}

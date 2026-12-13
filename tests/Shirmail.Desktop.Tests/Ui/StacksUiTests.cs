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
        Assert.Equal(["StackPin", "StackUnpin", "StackCreateRule", "StackCleanup", "StackDelete"], menu.Keys);
        more.Flyout!.ShowAt(more);
        UiHarness.Pump();
        Assert.True(menu["StackPin"].IsVisible && !menu["StackUnpin"].IsVisible);
        Assert.True(menu["StackCleanup"].IsVisible, "a newsletter leads to Clean-up");
        Assert.True(menu["StackCreateRule"].IsVisible);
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
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// "Manage subscriptions" of an account: its mailing lists, their messages, leaving them and deleting their mail
/// through a background queue that outlives the window and Shirmail itself, with a notification when it is over.
/// </summary>
public sealed class SubscriptionsUiTests
{
    private static UiHarness Mailbox(AppTheme theme = AppTheme.Light, string language = "en")
    {
        var harness = new UiHarness(language, theme);
        var inbox = harness.Server["INBOX"];
        for (var i = 0; i < 6; i++)
        {
            inbox.Add("Deals Daily", "offers@deals.test", $"Offer {i}", "Buy now.", UiHarness.Now.AddDays(-i), seen: i % 2 == 0);
        }

        for (var i = 0; i < 3; i++)
        {
            inbox.Add("Weekly Letter", "news@letter.test", $"Issue {i}", "This week.", UiHarness.Now.AddDays(-10 - i), seen: true);
        }

        inbox.Add("Alice Martin", "alice@home.test", "Dinner", "See you tonight.", UiHarness.Now.AddHours(-2), seen: true);
        harness.Server.Lists["offers@deals.test"] = "<https://deals.test/unsubscribe/42>";
        harness.Server.Lists["news@letter.test"] = "<https://letter.test/leave>";
        UiHarness.Run(harness.AddAccountAsync);
        return harness;
    }

    private static (ShellViewModel Shell, Views.MainWindow Window) Start(UiHarness harness)
    {
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (shell, window);
    }

    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(AppTheme theme = AppTheme.Light, string language = "en")
    {
        var harness = Mailbox(theme, language);
        var (shell, window) = Start(harness);
        return (harness, shell, window);
    }

    private static SubscriptionsViewModel OpenPage(ShellViewModel shell)
    {
        UiHarness.Run(() => shell.OpenSubscriptionsCommand.ExecuteAsync(shell.CurrentAccount));
        var page = Assert.IsType<SubscriptionsViewModel>(shell.Overlay);
        UiHarness.WaitUntil(() => !page.IsLoading, "subscriptions search");
        UiHarness.Pump();
        return page;
    }

    private static SubscriptionRowViewModel Row(SubscriptionsViewModel page, string address) => page.Senders.Single(s => s.Address == address);

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_account_menu_lists_its_mailing_lists_and_their_messages(AppTheme theme, string language)
    {
        var (harness, shell, window) = Open(theme, language);
        using var _ = harness;
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";

        var header = UiHarness.Find<Button>(window, "CurrentAccountHeader");
        var menu = Assert.IsType<ContextMenu>(header.ContextMenu);
        menu.Open(header);
        UiHarness.Pump();
        var item = menu.Items.OfType<MenuItem>().Single(m => m.Name == "CurrentAccountMenuSubscriptions");
        Assert.True(item.IsVisible);
        Assert.Equal(harness.Localizer["subscriptions.menu"], item.Header);
        Assert.Same(shell.OpenSubscriptionsCommand, item.Command);
        menu.Close();

        var page = OpenPage(shell);
        Assert.Equal(["offers@deals.test", "news@letter.test"], page.Senders.Select(s => s.Address));
        Assert.Same(page.Senders[0], page.SelectedSender);
        Assert.Equal(6, page.Messages.Count);
        Assert.Equal("Offer 0", page.Messages[0].Subject);
        Assert.True(UiHarness.Find<Grid>(window, "SubscriptionsContent").IsVisible);
        UiHarness.Capture(window, $"subscriptions-list-{suffix}");

        page.SelectedMessage = page.Messages[0];
        UiHarness.WaitUntil(() => !page.IsPreviewLoading && page.PreviewText.Length > 0, "message preview");
        UiHarness.Pump();
        Assert.Contains("Buy now.", page.PreviewText, StringComparison.Ordinal);
        Assert.True(UiHarness.Find<DockPanel>(window, "SubscriptionPreview").IsVisible);
        UiHarness.Capture(window, $"subscriptions-preview-{suffix}");

        // Escape steps back: the message, then the window.
        shell.CloseOverlayCommand.Execute(null);
        Assert.False(page.IsPreviewOpen);
        Assert.Same(page, shell.Overlay);
        shell.CloseOverlayCommand.Execute(null);
        Assert.Null(shell.Overlay);
        window.Close();
    }

    [AvaloniaFact]
    public void A_click_anywhere_on_a_list_box_checks_it()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = OpenPage(shell);
        var list = UiHarness.Find<ListBox>(window, "SubscriptionSenders");
        var box = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
        var point = box.TranslatePoint(new Point(box.Bounds.Width - 30, box.Bounds.Height / 2), window)!.Value;

        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        UiHarness.Pump();
        var letter = Row(page, "news@letter.test");
        Assert.True(letter.IsChecked);
        Assert.Same(letter, page.SelectedSender);

        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        UiHarness.Pump();
        Assert.False(letter.IsChecked);
        window.Close();
    }

    [AvaloniaFact]
    public void Several_lists_are_left_in_the_background_and_their_mail_trashed_when_asked()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = OpenPage(shell);
        page.AllChecked = true;
        Assert.Equal(harness.Localizer.Plural("subscriptions.selected", 2), page.TargetText);
        Assert.Equal(2, page.CheckedCount);
        page.Senders[0].IsChecked = false;
        Assert.Equal(1, page.CheckedCount);
        Assert.False(page.AllChecked);
        Assert.Equal(page.Senders[1].Title, page.TargetText);
        page.Senders[0].IsChecked = true;
        Assert.True(page.AllChecked);

        page.UnsubscribeCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(page.IsAsking);
        Assert.Contains(harness.Localizer["subscriptions.ask.background"], page.AskLines);
        Assert.Empty(harness.OneClick.Requests);
        page.AlsoDelete = true;
        UiHarness.Capture(window, "subscriptions-ask");

        UiHarness.Run(() => page.ConfirmUnsubscribeCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => page.Senders.All(s => s.IsUnsubscribed && s.IsDeleted), "queue done");
        Assert.Equal(["https://deals.test/unsubscribe/42", "https://letter.test/leave"], harness.OneClick.Requests.Select(u => u.ToString()).Order());
        Assert.Equal(9, harness.Server["Trash"].Messages.Count);
        Assert.DoesNotContain(harness.Server["INBOX"].Messages.Values, m => m.Message.From?.Address is "offers@deals.test" or "news@letter.test");
        Assert.Contains(harness.Server["INBOX"].Messages.Values, m => m.Message.From?.Address == "alice@home.test");
        UiHarness.WaitUntil(() => page.ResultText.StartsWith(harness.Localizer.Plural("subscriptions.result.left", 2), StringComparison.Ordinal), "batch summary");

        // The window was open: its own summary, no notification.
        Assert.False(shell.HasToast);
        Assert.Empty(UiHarness.Run(() => harness.UnsubscribeQueue.ListAsync(CancellationToken.None)));
        UiHarness.Capture(window, "subscriptions-done");
        window.Close();
    }

    [AvaloniaFact]
    public void A_second_unsubscribe_can_start_while_the_first_waits_in_the_queue()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.OneClick.Hold = new TaskCompletionSource();
        var page = OpenPage(shell);

        page.SelectedSender = Row(page, "offers@deals.test");
        page.UnsubscribeCommand.Execute(null);
        UiHarness.Run(() => page.ConfirmUnsubscribeCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => Row(page, "offers@deals.test").IsQueued, "first queued");

        page.SelectedSender = Row(page, "news@letter.test");
        Assert.True(page.UnsubscribeCommand.CanExecute(null));
        page.UnsubscribeCommand.Execute(null);
        UiHarness.Run(() => page.ConfirmUnsubscribeCommand.ExecuteAsync(null));
        Assert.True(Row(page, "news@letter.test").IsQueued);
        UiHarness.Pump();
        UiHarness.Capture(window, "subscriptions-queued");

        harness.OneClick.Hold.SetResult();
        UiHarness.WaitUntil(() => page.Senders.All(s => s.IsUnsubscribed && !s.IsQueued), "both done");
        Assert.Equal(2, harness.OneClick.Requests.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void The_queue_goes_on_with_the_window_closed_and_a_notification_says_when_it_is_over()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.OneClick.Hold = new TaskCompletionSource();
        var page = OpenPage(shell);
        page.SelectedSender = Row(page, "offers@deals.test");
        page.UnsubscribeCommand.Execute(null);
        page.AlsoDelete = true;
        UiHarness.Run(() => page.ConfirmUnsubscribeCommand.ExecuteAsync(null));

        page.CloseCommand.Execute(null);
        Assert.Null(shell.Overlay);
        harness.OneClick.Hold.SetResult();
        UiHarness.WaitUntil(() => shell.HasToast, "notification");

        Assert.Equal(["https://deals.test/unsubscribe/42"], harness.OneClick.Requests.Select(u => u.ToString()));
        Assert.Equal(6, harness.Server["Trash"].Messages.Count);
        var toast = shell.Toast!;
        Assert.True(toast.IsSuccess);
        Assert.Contains(harness.Localizer.Plural("subscriptions.result.left", 1), toast.Message, StringComparison.Ordinal);
        Assert.Contains(harness.Localizer.Plural("cleanup.done.Trash", 6), toast.Message, StringComparison.Ordinal);
        Assert.True(UiHarness.Find<Border>(window, "ToastCard").IsVisible);
        UiHarness.Capture(window, "subscriptions-toast");

        shell.CloseToastCommand.Execute(null);
        Assert.False(shell.HasToast);
        window.Close();
    }

    [AvaloniaFact]
    public void What_was_left_in_the_queue_when_Shirmail_quit_is_done_at_the_next_start()
    {
        using var harness = Mailbox();
        var account = UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)).Single();
        var job = new UnsubscribeJob(0, Guid.NewGuid(), account.Id, "news@letter.test", "Weekly Letter", "<https://letter.test/leave>", true, "unsubscribe",
            QueueStep.Pending, QueueStep.Pending, 0, UiHarness.Now);
        UiHarness.Run(() => harness.UnsubscribeQueue.AddAsync([job], CancellationToken.None));

        var (shell, window) = Start(harness);
        UiHarness.WaitUntil(() => shell.HasToast, "notification at start");
        Assert.Equal(["https://letter.test/leave"], harness.OneClick.Requests.Select(u => u.ToString()));
        Assert.Equal(3, harness.Server["Trash"].Messages.Count);
        Assert.Empty(UiHarness.Run(() => harness.UnsubscribeQueue.ListAsync(CancellationToken.None)));
        window.Close();
    }

    [AvaloniaFact]
    public void A_list_waiting_in_the_queue_shows_it_when_the_window_opens_again()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.OneClick.Hold = new TaskCompletionSource();
        var page = OpenPage(shell);
        page.SelectedSender = Row(page, "offers@deals.test");
        page.UnsubscribeCommand.Execute(null);
        UiHarness.Run(() => page.ConfirmUnsubscribeCommand.ExecuteAsync(null));
        page.CloseCommand.Execute(null);

        var again = OpenPage(shell);
        Assert.True(Row(again, "offers@deals.test").IsQueued);
        Assert.False(Row(again, "offers@deals.test").CanUnsubscribe);
        harness.OneClick.Hold.SetResult();
        UiHarness.WaitUntil(() => Row(again, "offers@deals.test").IsUnsubscribed, "done in the reopened window");
        Assert.False(shell.HasToast);
        window.Close();
    }

    [AvaloniaFact]
    public void A_refused_request_is_tried_three_times_then_reported()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        harness.OneClick.Refuse = true;
        harness.OneClick.Hold = new TaskCompletionSource();
        var page = OpenPage(shell);
        page.SelectedSender = Row(page, "offers@deals.test");
        page.UnsubscribeCommand.Execute(null);
        UiHarness.Run(() => page.ConfirmUnsubscribeCommand.ExecuteAsync(null));
        page.CloseCommand.Execute(null);
        // Refused only once the page is closed: open, it would show the result itself.
        harness.OneClick.Hold.SetResult();

        UiHarness.WaitUntil(() => shell.HasToast, "notification");
        Assert.Equal(UnsubscribeWorker.MaxAttempts, harness.OneClick.Requests.Count);
        Assert.False(shell.Toast!.IsSuccess);
        Assert.Equal(harness.Localizer.Plural("subscriptions.result.failed", 1), shell.Toast.Message);
        UiHarness.Capture(window, "subscriptions-toast-failed");
        window.Close();
    }

    [AvaloniaFact]
    public void Nothing_is_sent_when_the_question_is_cancelled()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = OpenPage(shell);
        page.UnsubscribeCommand.Execute(null);
        Assert.True(page.IsAsking);

        shell.CloseOverlayCommand.Execute(null);
        Assert.False(page.IsAsking);
        Assert.Same(page, shell.Overlay);
        Assert.Empty(harness.OneClick.Requests);
        Assert.False(page.Senders[0].IsUnsubscribed);
        window.Close();
    }

    [AvaloniaFact]
    public void All_messages_of_the_list_selected_go_to_the_trash_after_confirmation()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var page = OpenPage(shell);
        page.SelectedSender = Row(page, "news@letter.test");

        var pending = page.DeleteMessagesCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        Assert.Contains(harness.Localizer.Plural("cleanup.messages", 3), Assert.IsType<ConfirmViewModel>(shell.Overlay).Message, StringComparison.Ordinal);
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);

        Assert.Same(page, shell.Overlay);
        UiHarness.WaitUntil(() => Row(page, "news@letter.test").IsDeleted, "messages trashed");
        Assert.Equal(3, harness.Server["Trash"].Messages.Count);
        Assert.False(Row(page, "news@letter.test").IsUnsubscribed);
        Assert.Empty(harness.OneClick.Requests);
        Assert.True(page.HasNoMessages);
        Assert.False(page.DeleteMessagesCommand.CanExecute(null));
        window.Close();
    }
}

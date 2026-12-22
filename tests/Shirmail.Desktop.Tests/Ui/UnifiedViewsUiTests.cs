// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// The views over every account, in a section of their own named as such: all inboxes, unread, flagged, and the
/// sent messages, drafts and spam of every account in one list each.
/// </summary>
public sealed class UnifiedViewsUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, Account Work) Open(string language = "en", AppTheme theme = AppTheme.Light)
    {
        var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var work = Account.Create(
            new ManualAccountSettings(
                "Work",
                "work@example.org",
                "work",
                new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
                new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)),
            UiHarness.Now.AddMinutes(1));
        UiHarness.Run(async () =>
        {
            await harness.Accounts.AddAsync(work, CancellationToken.None);
            await harness.Vault.StoreAsync(new SecretKey(work.Id, SecretPurpose.Password), "test-only", CancellationToken.None);
        });
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.SyncOtherAccountsAsync(CancellationToken.None));
        return (harness, shell, window, work);
    }

    [AvaloniaTheory]
    [InlineData("en", AppTheme.Light, "All accounts", "2 accounts")]
    [InlineData("fr", AppTheme.Dark, "Tous les comptes", "2 comptes")]
    public void The_section_says_it_gathers_every_account_and_folds_away(string language, AppTheme theme, string title, string count)
    {
        var (harness, shell, window, _) = Open(language, theme);
        using var _ = harness;
        UiHarness.Pump();

        Assert.Equal(count, shell.UnifiedAccountsText);
        Assert.Contains(count, UiHarness.Find<Button>(window, "UnifiedHeader").GetValue(Avalonia.Automation.AutomationProperties.NameProperty), StringComparison.Ordinal);
        Assert.Contains(window.GetVisualDescendantsOfType<TextBlock>(), t => t.Text == title);
        foreach (var name in new[] { "AllInboxesNavButton", "UnreadEverywhereNavButton", "FlaggedEverywhereNavButton", "UnifiedSentNavButton", "UnifiedDraftsNavButton", "UnifiedSpamNavButton" })
        {
            Assert.True(UiHarness.Find<Button>(window, name).IsEffectivelyVisible, name);
        }

        UiHarness.Capture(window, $"navigation-unified-{theme.ToString().ToLowerInvariant()}-{language}");

        shell.ToggleUnifiedCommand.Execute(null);
        UiHarness.Pump();
        Assert.False(UiHarness.Find<StackPanel>(window, "UnifiedViews").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Spam_sent_and_drafts_of_every_account_each_open_in_one_list()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        harness.Server["Spam"].Add("Lottery", "win@lottery.example.org", "You won", "Claim it now.", UiHarness.Now.AddMinutes(-30));
        harness.Server["Sent"].Add("Hélène", "helene@example.org", "Devis envoyé", "Voici le devis.", UiHarness.Now.AddMinutes(-20));

        // Both accounts read their Spam folder with their inbox while the view is shown.
        UiHarness.Run(() => shell.ShowUnifiedFolderCommand.ExecuteAsync(SpecialFolder.Junk));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 2, "the spam of both accounts");
        Assert.True(shell.IsUnifiedSpamShown);
        Assert.False(shell.IsAllInboxesShown);
        Assert.Equal("All spam", mailbox.Title);
        Assert.True(mailbox.IsJunkShown);
        Assert.Equal(2, mailbox.UnifiedFolders.Count);
        Assert.All(mailbox.Messages, m => Assert.Contains(m.Summary.FolderId, mailbox.UnifiedFolders.Keys));
        UiHarness.Pump();
        Assert.Contains("selected", UiHarness.Find<Button>(window, "UnifiedSpamNavButton").Classes);

        UiHarness.Run(() => shell.ShowUnifiedFolderCommand.ExecuteAsync(SpecialFolder.Sent));
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 2, "the sent messages of both accounts");
        Assert.True(shell.IsUnifiedSentShown);
        Assert.False(shell.IsUnifiedSpamShown);
        Assert.Equal("All sent", mailbox.Title);
        Assert.False(mailbox.IsJunkShown);
        Assert.Contains(mailbox.Messages, m => m.Owner?.Id == work.Id);
        Assert.Contains(mailbox.Messages, m => m.Owner?.Id != work.Id);


        UiHarness.Run(() => shell.ShowAllInboxesCommand.ExecuteAsync(null));
        Assert.True(shell.IsAllInboxesShown);
        Assert.False(shell.IsUnifiedSentShown);
        Assert.Equal("All inboxes", mailbox.Title);
        window.Close();
    }
    [AvaloniaTheory]
    [InlineData("en", AppTheme.Light)]
    [InlineData("fr", AppTheme.Dark)]
    public void A_unified_folder_never_read_downloads_at_once_with_an_animation_and_shows_each_message_as_it_arrives(string language, AppTheme theme)
    {
        var (harness, shell, window, work) = Open(language, theme);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        for (var i = 0; i < 40; i++)
        {
            harness.Server["Spam"].Add("Lottery", $"win{i}@lottery.example.org", $"You won {i}", "Claim it now.", UiHarness.Now.AddMinutes(-30 - i));
        }

        // Clicked: no refresh needed. Held on the server, the list shows a loading animation, never "no messages".
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Server.HeldFolders["Spam"] = held;
        UiHarness.Run(() => shell.ShowUnifiedFolderCommand.ExecuteAsync(SpecialFolder.Junk));
        UiHarness.WaitUntil(() => mailbox.ShowsFolderLoader, "loading animation");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "FolderLoader").IsVisible);
        Assert.False(UiHarness.Find<TextBlock>(window, "EmptyFolderText").IsVisible);

        // Under the title, in small: which mailboxes the list gathers.
        var subtitle = UiHarness.Find<TextBlock>(window, "ListSubtitle");
        Assert.Contains("work@example.org", subtitle.Text, StringComparison.Ordinal);
        Assert.Contains("helene@example.org", subtitle.Text, StringComparison.Ordinal);
        UiHarness.Capture(window, $"unified-spam-loading-{theme.ToString().ToLowerInvariant()}-{language}");

        // Released: the messages appear page by page, without waiting for a pass or the refresh button.
        held.SetResult();
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 80 && !mailbox.IsFolderDownloading, "both accounts' spam");
        Assert.Contains(mailbox.Messages, m => m.Owner?.Id == work.Id);
        UiHarness.Pump();
        Assert.False(UiHarness.Find<StackPanel>(window, "FolderLoader").IsVisible);
        UiHarness.Capture(window, $"unified-spam-loaded-{theme.ToString().ToLowerInvariant()}-{language}");
        window.Close();
    }

    [AvaloniaFact]
    public void The_name_given_to_an_account_is_shown_above_its_messages()
    {
        var harness = new UiHarness();
        using var _ = harness;
        UiHarness.Run(harness.AddAccountAsync);
        var account = UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)).Single();
        UiHarness.Run(() => harness.Accounts.UpdateAsync(account with { MenuName = "Work" }, CancellationToken.None));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Pump();
        Assert.Equal("Work", UiHarness.Find<TextBlock>(window, "ListSubtitle").Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_refresh_button_spins_and_the_list_shows_a_bar_while_the_folder_is_read_again()
    {
        var (harness, shell, window, _) = Open();
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        UiHarness.Pump();
        Assert.Equal("helene@example.org", UiHarness.Find<TextBlock>(window, "ListSubtitle").Text);
        Assert.False(UiHarness.Find<ContentControl>(window, "RefreshSpinner").IsVisible);

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Server.HeldFolders["INBOX"] = held;
        harness.Server["INBOX"].Add("New", "new@example.org", "Arrived", "Body.", UiHarness.Now);
        var refresh = shell.RefreshCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => mailbox.IsRefreshing, "refreshing");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ContentControl>(window, "RefreshSpinner").IsVisible);
        Assert.Equal(mailbox.Messages.Count > 0, mailbox.ShowsFolderProgress);
        Assert.False(mailbox.IsEmpty);

        held.SetResult();
        UiHarness.Run(() => refresh);
        Assert.False(mailbox.IsRefreshing);
        Assert.Contains(mailbox.Messages, m => m.Summary.Subject == "Arrived");
        UiHarness.Pump();
        Assert.False(UiHarness.Find<ContentControl>(window, "RefreshSpinner").IsVisible);
        window.Close();
    }
}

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
/// Every account in the navigation: views over every account at the top, then one section per
/// account; any folder of any account opens with one click, without switching accounts first.
/// </summary>
public sealed class AccountNavigationUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, Account Work) Open(AppTheme theme = AppTheme.Light)
    {
        var harness = new UiHarness(theme: theme);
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
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Every_account_has_its_section_and_its_folders_open_in_one_click(AppTheme theme)
    {
        var (harness, shell, window, work) = Open(theme);
        using var _ = harness;
        var first = shell.Mailbox!.Account;
        UiHarness.Pump();

        // The account shown, with its own lists; the other one folded, with its unread count.
        Assert.True(UiHarness.Find<StackPanel>(window, "ViewsSection").IsVisible);
        Assert.Equal(first.EmailAddress, UiHarness.Find<TextBlock>(window, "CurrentAccountLabel").Text);
        Assert.Empty(shell.AccountsBefore);
        var other = Assert.Single(shell.AccountsAfter);
        Assert.Equal(work.Id, other.Account.Id);
        Assert.False(other.IsExpanded);
        Assert.Equal("12", other.UnreadText);

        other.ToggleExpandedCommand.Execute(null);
        UiHarness.Pump();
        Assert.Contains(other.SystemFolders, f => f.Folder.Role == SpecialFolder.Inbox);
        Assert.Equal("Folders (5)", other.UserFoldersTitle);
        UiHarness.Capture(window, $"navigation-accounts-{theme.ToString().ToLowerInvariant()}");

        // A folder of the other account opens directly: that account is shown, on that folder.
        var clients = other.UserFolders.Single(f => f.Folder.Path == "Clients");
        UiHarness.Run(() => shell.OpenAccountFolderCommand.ExecuteAsync(clients));
        Assert.Equal(work.Id, shell.Mailbox!.Account.Id);
        Assert.Equal("Clients", shell.Mailbox.SelectedFolder?.Folder.Path);
        Assert.Equal(work.EmailAddress, UiHarness.Find<TextBlock>(window, "CurrentAccountLabel").Text);
        Assert.Equal(first.Id, Assert.Single(shell.AccountsBefore).Account.Id);
        Assert.Empty(shell.AccountsAfter);
        window.Close();
    }

    [AvaloniaFact]
    public void Unread_view_shows_the_unread_messages_of_every_inbox()
    {
        var (harness, shell, window, _) = Open();
        using var _ = harness;

        UiHarness.Run(() => shell.ShowUnreadEverywhereCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.Mailbox!.Messages.Count == 24, "unread of every inbox");
        Assert.True(shell.IsUnreadEverywhereShown);
        Assert.False(shell.IsAllInboxesShown);
        UiHarness.Pump();
        Assert.Contains("selected", UiHarness.Find<Button>(window, "UnreadEverywhereNavButton").Classes);
        Assert.DoesNotContain("selected", UiHarness.Find<Button>(window, "AllInboxesNavButton").Classes);

        UiHarness.Run(() => shell.ShowAllInboxesCommand.ExecuteAsync(null));
        Assert.True(shell.IsAllInboxesShown);
        Assert.False(shell.Mailbox!.UnreadOnly);
        window.Close();
    }

    [AvaloniaFact]
    public void The_account_shown_folds_away_like_the_others()
    {
        var (harness, shell, window, _) = Open();
        using var _ = harness;
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ListBox>(window, "SystemFolderList").IsEffectivelyVisible);

        UiHarness.Find<Button>(window, "CurrentAccountHeader").Command!.Execute(null);
        UiHarness.Pump();
        Assert.False(shell.IsCurrentAccountExpanded);
        Assert.False(UiHarness.Find<StackPanel>(window, "CurrentAccountFolders").IsVisible);
        Assert.False(UiHarness.Find<ListBox>(window, "SystemFolderList").IsEffectivelyVisible);
        UiHarness.Capture(window, "navigation-current-account-folded");

        shell.ToggleCurrentAccountCommand.Execute(null);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ListBox>(window, "SystemFolderList").IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Clicking_a_folded_account_unfolds_it_on_its_inbox_and_its_inbox_keeps_it_unfolded()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;
        var first = shell.Accounts.Single(a => a.Account.Id != work.Id);
        var other = Assert.Single(shell.AccountsAfter);
        Assert.False(other.IsExpanded);

        // The header of the folded account: unfolded, shown, on its inbox, as if the inbox had been clicked.
        UiHarness.Run(() => shell.OpenAccountHeaderCommand.ExecuteAsync(other));
        Assert.True(other.IsExpanded);
        Assert.Equal(work.Id, shell.Mailbox!.Account.Id);
        Assert.Equal(SpecialFolder.Inbox, shell.Mailbox.SelectedFolder?.Folder.Role);
        Assert.True(shell.IsCurrentAccountExpanded);
        Assert.False(first.IsExpanded);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "CurrentAccountFolders").IsVisible);

        // Its inbox, clicked afterwards, keeps it unfolded.
        var inbox = shell.Mailbox.SystemFolders.First(f => f.Folder.Role == SpecialFolder.Inbox);
        shell.Mailbox.SelectedFolder = shell.Mailbox.SystemFolders.First(f => f.Folder.Role != SpecialFolder.Inbox);
        shell.Mailbox.SelectedFolder = inbox;
        UiHarness.Pump();
        Assert.True(shell.IsCurrentAccountExpanded);
        Assert.True(UiHarness.Find<StackPanel>(window, "CurrentAccountFolders").IsVisible);

        // The account folded by its own header, then another account shown and the first one shown again:
        // it comes back unfolded on its inbox.
        UiHarness.Run(() => shell.ToggleCurrentAccountCommand.ExecuteAsync(null));
        Assert.False(shell.IsCurrentAccountExpanded);
        UiHarness.Run(() => shell.OpenAccountHeaderCommand.ExecuteAsync(first));
        Assert.Equal(first.Account.Id, shell.Mailbox!.Account.Id);
        Assert.True(shell.IsCurrentAccountExpanded);
        UiHarness.Run(() => shell.OpenAccountHeaderCommand.ExecuteAsync(shell.Accounts.Single(a => a.Account.Id == work.Id)));
        Assert.True(shell.IsCurrentAccountExpanded);
        Assert.Equal(SpecialFolder.Inbox, shell.Mailbox!.SelectedFolder?.Folder.Role);
        window.Close();
    }

    [AvaloniaFact]
    public void Flagged_view_shows_the_flagged_messages_of_every_account()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;

        UiHarness.Run(() => shell.ShowFlaggedEverywhereCommand.ExecuteAsync(null));
        var mailbox = shell.Mailbox!;
        Assert.True(shell.IsFlaggedEverywhereShown);
        Assert.False(shell.IsAllInboxesShown);
        Assert.Equal(2, mailbox.Messages.Count);
        Assert.All(mailbox.Messages, m => Assert.True(m.IsFlagged));
        Assert.Contains(mailbox.Messages, m => m.Owner?.Id == work.Id);
        Assert.Contains(mailbox.Messages, m => m.Owner?.Id != work.Id);
        UiHarness.Pump();
        Assert.Contains("selected", UiHarness.Find<Button>(window, "FlaggedEverywhereNavButton").Classes);
        Assert.Equal(harness.Localizer["nav.flaggedEverywhere"], mailbox.Title);
        Assert.Equal(Shirmail.Desktop.Icons.IconKind.Star, mailbox.TitleIcon);

        // Something typed: a search again, named so.
        mailbox.SearchText = "report";
        Assert.Equal(harness.Localizer["search.title"], mailbox.Title);
        window.Close();
    }
}

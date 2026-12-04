// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Accounts;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The INBOX of every account in one list; each message keeps its account for every action.</summary>
public sealed class UnifiedInboxUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, Account Work) Open()
    {
        var harness = new UiHarness();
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

    [AvaloniaFact]
    public void All_inboxes_merge_every_account_newest_first_and_show_the_account()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;
        var button = UiHarness.Find<Button>(window, "AllInboxesNavButton");
        Assert.True(button.IsVisible);

        UiHarness.Run(() => shell.ShowAllInboxesCommand.ExecuteAsync(null));
        var mailbox = shell.Mailbox!;

        Assert.True(mailbox.IsUnified);
        Assert.Contains("selected", button.Classes);
        Assert.Null(mailbox.SelectedFolder);
        Assert.Equal("All inboxes", mailbox.Title);
        Assert.Equal(24, mailbox.Messages.Count);
        Assert.Equal(12, mailbox.Messages.Count(m => m.Owner?.Id == work.Id));
        Assert.Equal(mailbox.Messages.OrderByDescending(m => m.Summary.Date).Select(m => m.Summary.Date), mailbox.Messages.Select(m => m.Summary.Date));
        Assert.Equal("24", shell.AllInboxesUnreadText);
        Assert.Contains(window.GetVisualDescendants().OfType<Border>(), b => b.Name == "AccountDot" && b.IsVisible);
        UiHarness.Capture(window, "unified-inbox");

        // Choosing a folder leaves the unified inbox.
        mailbox.SelectedFolder = mailbox.SystemFolders[0];
        UiHarness.WaitUntil(() => !mailbox.IsLoading, "folder loaded");
        Assert.False(mailbox.IsUnified);
        Assert.Equal(12, mailbox.Messages.Count);
        Assert.All(mailbox.Messages, m => Assert.False(m.ShowAccount));
        window.Close();
    }

    [AvaloniaFact]
    public void A_message_of_another_account_is_read_and_answered_from_that_account()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.ShowAllInboxesCommand.ExecuteAsync(null));
        var mailbox = shell.Mailbox!;
        Assert.NotEqual(work.Id, mailbox.Account.Id);

        var item = mailbox.Messages.First(m => m.Owner?.Id == work.Id && m.Sender == "Sophie Martin");
        mailbox.SelectedMessage = item;
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message of the other account loaded");
        Assert.Equal(2, mailbox.Reading.Attachments.Count);
        Assert.False(item.IsUnread);
        UiHarness.WaitUntil(() => mailbox.MoveTargets.Count > 0, "move targets of the owner account");
        Assert.DoesNotContain(mailbox.MoveTargets, f => f.Folder.Id == item.Summary.FolderId);

        UiHarness.Run(() => mailbox.ReplyCommand.ExecuteAsync(null));
        UiHarness.Pump();
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        Assert.Contains("work@example.org", compose.FromText, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Search_in_all_inboxes_covers_every_account()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.ShowAllInboxesCommand.ExecuteAsync(null));
        var mailbox = shell.Mailbox!;

        mailbox.SearchText = "contrat";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));

        Assert.Equal(2, mailbox.Messages.Count);
        Assert.Contains(mailbox.Messages, m => m.Owner?.Id == work.Id);
        Assert.Contains(mailbox.Messages, m => m.Owner?.Id == mailbox.Account.Id);

        UiHarness.Run(() => mailbox.ClearSearchCommand.ExecuteAsync(null));
        Assert.True(mailbox.IsUnified);
        Assert.Equal(24, mailbox.Messages.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void With_one_account_there_is_no_unified_inbox()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        UiHarness.Pump();
        Assert.False(UiHarness.Find<Button>(window, "AllInboxesNavButton").IsEffectivelyVisible);
        Assert.False(UiHarness.Find<StackPanel>(window, "ViewsSection").IsVisible);
        UiHarness.Run(() => shell.ShowAllInboxesCommand.ExecuteAsync(null));
        Assert.False(shell.Mailbox!.IsUnified);
        window.Close();
    }
}

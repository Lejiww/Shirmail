// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>New mail a rule moves out of the inbox: said in the notification, above the list and in the message, and followed when pressed.</summary>
public sealed class RuleSortingUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) OpenWithRule()
    {
        var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var account = shell.Mailbox!.Account;
        var factures = UiHarness.Run(() => harness.Queries.GetFoldersAsync(account.Id, CancellationToken.None)).Single(f => f.Name == "Factures");
        UiHarness.Run(() => harness.Rules.SaveAsync(MailRule.Simple(account.Id, "Bills", RuleField.Subject, "Facture 12", RuleAction.Move, factures.Id), CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaFact]
    public void A_notification_of_mail_a_rule_moved_says_where_it_went_and_pressing_it_opens_it_there()
    {
        var (harness, shell, window) = OpenWithRule();
        using var _ = harness;
        harness.Session.Current = harness.Session.Current with { NotificationDetail = NotificationDetail.SenderAndSubject };
        shell.IsWindowActive = false;

        harness.Server["INBOX"].Add("EDF", "factures@edf.example.org", "Facture 12", "Votre facture.", UiHarness.Now.AddMinutes(5), messageId: "<f12@edf.example.org>");
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        var (title, body) = Assert.Single(harness.Notifier.Shown);
        Assert.Equal(shell.Mailbox!.Account.EmailAddress, title);
        Assert.Equal("EDF: Facture 12\nMoved to Factures by the rule “Bills”", body);

        // Above the list: where the rules put the new mail.
        var mailbox = shell.Mailbox;
        var sorted = Assert.Single(mailbox.SortedFolders);
        Assert.Equal("Factures", sorted.Name);
        Assert.Equal("Your rules sorted 1 new message:", mailbox.SortedFoldersText);
        UiHarness.Pump();
        UiHarness.Capture(window, "rules-sorted-banner");

        // Pressed: the folder the rule chose opens, with the message selected once the server has moved it.
        harness.Notifier.LastClicked!.Invoke();
        UiHarness.WaitUntil(() => shell.Mailbox?.SelectedMessage?.Subject == "Facture 12", "the moved message shown");
        Assert.Equal("Factures", shell.Mailbox!.SelectedFolder?.Folder.Name);
        Assert.False(shell.Mailbox.HasSortedFolders);

        // The message says why it is there.
        UiHarness.WaitUntil(() => shell.Mailbox.Reading.HasSortedByRule, "the rule named in the message");
        Assert.StartsWith("Sorted into this folder by the rule “Bills” on ", shell.Mailbox.Reading.SortedByRuleText, StringComparison.Ordinal);
        UiHarness.Pump();
        UiHarness.Capture(window, "rules-sorted-message");
        window.Close();
    }

    [AvaloniaFact]
    public void The_banner_opens_the_folder_the_rules_filled_and_the_folder_shows_the_new_mail()
    {
        var (harness, shell, window) = OpenWithRule();
        using var _ = harness;

        harness.Server["INBOX"].Add("EDF", "factures@edf.example.org", "Facture 12", "Votre facture.", UiHarness.Now.AddMinutes(5), messageId: "<f12@edf.example.org>");
        harness.Server["INBOX"].Add("EDF", "factures@edf.example.org", "Facture 12 bis", "Rectificatif.", UiHarness.Now.AddMinutes(6), messageId: "<f12b@edf.example.org>");
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        var mailbox = shell.Mailbox!;
        var sorted = Assert.Single(mailbox.SortedFolders);
        Assert.Equal(2, sorted.Count);
        Assert.Equal("Open Factures: 2 messages sorted here by your rules", sorted.AccessibleName);
        Assert.Null(harness.Notifier.Shown.FirstOrDefault().Title); // the window was in front: the banner says it

        mailbox.OpenSortedFolderCommand.Execute(sorted);
        Assert.Equal("Factures", mailbox.SelectedFolder?.Folder.Name);
        Assert.False(mailbox.HasSortedFolders);
        UiHarness.WaitUntil(() => mailbox.Messages.Count(m => m.Summary.Subject.StartsWith("Facture 12", StringComparison.Ordinal)) == 2, "the sorted mail in its folder");
        window.Close();
    }

    [AvaloniaFact]
    public void An_empty_folder_says_so_under_the_banner_not_on_it()
    {
        var (harness, shell, window) = OpenWithRule();
        using var _ = harness;

        harness.Server["INBOX"].Add("EDF", "factures@edf.example.org", "Facture 12", "Votre facture.", UiHarness.Now.AddMinutes(5), messageId: "<f12@edf.example.org>");
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        var mailbox = shell.Mailbox!;
        Assert.True(mailbox.HasSortedFolders);
        mailbox.SelectedFolder = mailbox.SystemFolders.Concat(mailbox.UserFolders).First(f => f.Folder.TotalCount == 0 && f.Folder.Name != "Factures");
        UiHarness.WaitUntil(() => mailbox.IsEmpty && !mailbox.ShowsFolderLoader, "an empty folder shown");
        UiHarness.Pump();

        var banner = UiHarness.Find<Border>(window, "SortedByRulesBanner");
        var empty = UiHarness.Find<TextBlock>(window, "EmptyFolderText");
        Assert.True(banner.IsVisible);
        Assert.True(empty.IsVisible);
        var bannerBottom = banner.TranslatePoint(new Point(0, banner.Bounds.Height), window)!.Value.Y;
        var emptyTop = empty.TranslatePoint(new Point(0, 0), window)!.Value.Y;
        Assert.True(emptyTop >= bannerBottom, $"the empty text ({emptyTop}) starts under the banner ({bannerBottom})");
        window.Close();
    }

    [AvaloniaFact]
    public void Mail_sent_to_the_trash_by_a_rule_is_not_offered_in_the_banner()
    {
        var harness = new UiHarness();
        using var _ = harness;
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var account = shell.Mailbox!.Account;
        UiHarness.Run(() => harness.Rules.SaveAsync(MailRule.Simple(account.Id, "Bin", RuleField.Subject, "Promo", RuleAction.Trash), CancellationToken.None));

        harness.Server["INBOX"].Add("Shop", "deals@shop.example.org", "Promo", "-50 %", UiHarness.Now.AddMinutes(5), messageId: "<promo@shop.example.org>");
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));

        Assert.False(shell.Mailbox.HasSortedFolders);
        window.Close();
    }
}

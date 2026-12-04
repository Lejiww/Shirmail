// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>"Not spam", senders learnt from Report spam / Not spam, mail sorted by the lists, and the page that manages them.</summary>
public sealed class SenderListsUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void A_message_in_spam_offers_not_spam_which_brings_it_back_and_allows_its_sender(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        harness.Server["Spam"].Add("Invoice", "billing@shop.test", "Votre facture", "Bonjour", UiHarness.Now.AddDays(-1), seen: true);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        Assert.False(mailbox.IsJunkShown);

        mailbox.SelectedFolder = mailbox.SystemFolders.Single(f => f.Folder.Role == SpecialFolder.Junk);
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 1, "spam folder downloaded");
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();
        Assert.True(mailbox.IsJunkShown);
        Assert.True(UiHarness.Find<Button>(window, "NotSpamButton").IsVisible);
        Assert.False(UiHarness.Find<Button>(window, "SpamButton").IsVisible);
        var row = (ListBoxItem)UiHarness.Find<ListBox>(window, "MessageList").ContainerFromIndex(0)!;
        var owner = row.GetVisualDescendants().OfType<Control>().First(c => c.ContextMenu is not null);
        var menu = owner.ContextMenu!;
        menu.Open(owner);
        UiHarness.Pump();
        var visible = menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).Select(i => (string?)i.Header).ToList();
        Assert.Contains(harness.Localizer["action.notSpam"], visible);
        Assert.DoesNotContain(harness.Localizer["action.spam"], visible);
        menu.Close();
        UiHarness.Capture(window, $"spam-not-spam-{theme.ToString().ToLowerInvariant()}-{language}");

        UiHarness.Run(() => mailbox.NotSpamCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.Empty(harness.Server["Spam"].Messages);
        Assert.Contains(harness.Server["INBOX"].Messages.Values, m => m.Message.Subject == "Votre facture");
        var allowed = Assert.Single(UiHarness.Run(() => harness.Senders.ListAsync(CancellationToken.None)));
        Assert.Equal(("billing@shop.test", SenderListKind.Allowed), (allowed.Pattern, allowed.Kind));
        window.Close();
    }

    [AvaloniaFact]
    public void Report_spam_blocks_the_sender_and_their_next_message_goes_to_spam()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var reported = mailbox.Messages[0];
        var sender = reported.Summary.From!.Address;

        mailbox.SelectedMessage = reported;
        UiHarness.Run(() => mailbox.SpamCommand.ExecuteAsync(null));
        harness.WaitForServer();
        var blocked = Assert.Single(UiHarness.Run(() => harness.Senders.ListAsync(CancellationToken.None)));
        Assert.Equal((sender.ToLowerInvariant(), SenderListKind.Blocked), (blocked.Pattern, blocked.Kind));

        harness.Server["INBOX"].Add("Again", sender, "Encore", "Toujours moi.", UiHarness.Now, seen: false);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        harness.WaitForServer();
        Assert.DoesNotContain(harness.Server["INBOX"].Messages.Values, m => m.Message.Subject == "Encore");
        Assert.Contains(harness.Server["Spam"].Messages.Values, m => m.Message.Subject == "Encore");
        Assert.DoesNotContain(mailbox.Messages, m => m.Summary.Subject == "Encore");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Senders_page_adds_moves_and_removes_addresses_and_domains(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";
        UiHarness.Run(() => shell.OpenSendersCommand.ExecuteAsync(null));
        var page = Assert.IsType<SendersViewModel>(shell.Overlay);
        UiHarness.Pump();
        Assert.True(page.IsEmpty);
        Assert.True(UiHarness.Find<StackPanel>(window, "SendersEmpty").IsVisible);
        UiHarness.Capture(window, $"senders-empty-{suffix}");

        page.NewPattern = "not an address";
        UiHarness.Run(() => page.AddCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["senders.error.invalid"], page.ErrorText);

        page.NewPattern = "promo.test";
        UiHarness.Run(() => page.AddCommand.ExecuteAsync(null));
        page.NewPattern = "Spammer@Example.net";
        UiHarness.Run(() => page.AddCommand.ExecuteAsync(null));
        Assert.Equal(["@promo.test", "spammer@example.net"], page.Items.Select(i => i.Pattern));
        Assert.Equal(string.Empty, page.NewPattern);

        // Typing in the search or reading the lists again keeps the rows still listed.
        var promo = page.Items[0];
        page.SearchText = "promo";
        Assert.Same(promo, Assert.Single(page.Items));
        page.SearchText = string.Empty;
        UiHarness.Run(() => page.LoadAsync(CancellationToken.None));
        Assert.Same(promo, page.Items[0]);

        page.ShowAllowedCommand.Execute(null);
        Assert.True(page.IsEmpty);
        page.NewPattern = "friend@good.test";
        UiHarness.Run(() => page.AddCommand.ExecuteAsync(null));
        page.ShowBlockedCommand.Execute(null);
        UiHarness.Pump();
        Assert.Equal(harness.Localizer.Format("senders.tab.blocked", ("count", 2)), page.BlockedTabText);
        Assert.Equal(harness.Localizer.Format("senders.tab.allowed", ("count", 1)), page.AllowedTabText);
        UiHarness.Capture(window, $"senders-page-{suffix}");

        UiHarness.Run(() => page.MoveCommand.ExecuteAsync(page.Items.Single(i => i.Pattern == "spammer@example.net")));
        Assert.Equal(["@promo.test"], page.Items.Select(i => i.Pattern));
        page.SearchText = "nothing";
        Assert.True(page.HasNoMatch);
        page.SearchText = string.Empty;
        UiHarness.Run(() => page.RemoveCommand.ExecuteAsync(page.Items[0]));
        Assert.True(page.IsEmpty);
        page.ShowAllowedCommand.Execute(null);
        Assert.Equal(["friend@good.test", "spammer@example.net"], page.Items.Select(i => i.Pattern).Order());
        window.Close();
    }
}

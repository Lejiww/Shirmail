// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The menu of a message, about its sender: unsubscribe, delete all its mail, block it.</summary>
public sealed class SenderMenuUiTests
{
    private const string Sender = "offers@deals.test";

    private static (UiHarness Harness, ShellViewModel Shell, Views.MainWindow Window) Open(string language = "en")
    {
        var harness = new UiHarness(language);
        var inbox = harness.Server["INBOX"];
        for (var i = 0; i < 6; i++)
        {
            inbox.Add("Deals Daily", Sender, $"Offer {i}", "Buy now.", UiHarness.Now.AddMinutes(10 + i), flagged: i == 0);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.Mailbox!.SelectedMessage = shell.Mailbox.Messages.First(m => m.Summary.Subject == "Offer 3");
        UiHarness.Pump();
        return (harness, shell, window);
    }

    private static List<RemoteMessage> From(UiHarness harness, string folder) =>
        [.. harness.Server[folder].Messages.Values.Select(m => m.Message).Where(m => m.From?.Address == Sender)];

    private static void Answer(ShellViewModel shell, Task pending, bool confirm = true)
    {
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel || pending.IsCompleted, "confirmation");
        if (shell.Overlay is ConfirmViewModel dialog)
        {
            (confirm ? dialog.ConfirmCommand : dialog.CancelCommand).Execute(null);
        }

        UiHarness.Run(() => pending);
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("fr")]
    public void The_menu_of_a_message_has_an_entry_for_its_sender(string language)
    {
        var (harness, _, window) = Open(language);
        using var _1 = harness;
        var row = (ListBoxItem)UiHarness.Find<ListBox>(window, "MessageList").ContainerFromIndex(0)!;
        var owner = row.GetVisualDescendants().OfType<Grid>().First(g => g.ContextMenu is not null);
        var menu = owner.ContextMenu!;
        menu.Open(owner);
        UiHarness.Pump();

        var sender = menu.GetLogicalDescendants().OfType<MenuItem>().Single(i => i.Name == "SenderMenu");
        sender.IsSubMenuOpen = true;
        UiHarness.Settle(200);
        var entries = sender.GetLogicalChildren().OfType<MenuItem>().Where(i => i.IsVisible).ToList();
        Assert.Equal(4, entries.Count);
        Assert.All(entries, entry => Assert.NotNull(entry.Command));
        foreach (var label in entries.SelectMany(e => e.GetVisualDescendants().OfType<TextBlock>()).Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
        {
            Assert.True(label.Bounds.Width >= label.TextLayout.Width - 0.5, $"« {label.Text} » is cut");
        }

        UiHarness.Capture(window, $"context-menu-sender-{language}");
        menu.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Deleting_all_mail_of_a_sender_asks_with_the_count_and_keeps_the_starred_one()
    {
        var (harness, shell, window) = Open();
        using var _1 = harness;

        // Refused: nothing moves.
        Answer(shell, shell.DeleteAllFromSenderCommand.ExecuteAsync(null), confirm: false);
        Assert.Equal(6, From(harness, "INBOX").Count);

        var pending = shell.DeleteAllFromSenderCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "confirmation");
        var dialog = (ConfirmViewModel)shell.Overlay!;
        Assert.Contains("5 messages", dialog.Message, StringComparison.Ordinal);
        Assert.Contains(Sender, dialog.Message, StringComparison.Ordinal);
        Assert.Contains("Starred messages are kept", dialog.Message, StringComparison.Ordinal);
        UiHarness.Capture(window, "sender-delete-all-confirm");
        Answer(shell, pending);

        var left = Assert.Single(From(harness, "INBOX"));
        Assert.Equal("Offer 0", left.Subject);
        Assert.Equal(5, From(harness, "Trash").Count);
        Assert.Contains("5 messages", shell.StatusMessage, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Blocking_a_sender_is_confirmed_and_adds_it_to_the_blocked_list()
    {
        var (harness, shell, window) = Open();
        using var _1 = harness;

        Answer(shell, shell.BlockSenderCommand.ExecuteAsync(null), confirm: false);
        Assert.Empty(UiHarness.Run(() => harness.Senders.ListAsync(CancellationToken.None)));

        Answer(shell, shell.BlockSenderCommand.ExecuteAsync(null));
        var rule = Assert.Single(UiHarness.Run(() => harness.Senders.ListAsync(CancellationToken.None)));
        Assert.Equal(Sender, rule.Pattern);
        Assert.Equal(SenderListKind.Blocked, rule.Kind);
        Assert.Contains(Sender, shell.StatusMessage, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Unsubscribing_uses_the_way_the_message_declares()
    {
        var (harness, shell, window) = Open();
        using var _1 = harness;

        // No List-Unsubscribe header: said, and nothing is sent.
        UiHarness.Run(() => shell.UnsubscribeFromSenderCommand.ExecuteAsync(null));
        Assert.Null(shell.Overlay);
        Assert.Equal(harness.Localizer["sender.unsubscribe.none"], shell.StatusMessage);
        Assert.Empty(harness.OneClick.Requests);

        // One click declared: a single request, once confirmed.
        harness.Server.HeaderSections["Offer 3"] =
        [
            new HeaderField("List-Unsubscribe", "<https://deals.test/unsubscribe/42>, <mailto:leave@deals.test>", "List-Unsubscribe: <https://deals.test/unsubscribe/42>, <mailto:leave@deals.test>"),
            new HeaderField("List-Unsubscribe-Post", "List-Unsubscribe=One-Click", "List-Unsubscribe-Post: List-Unsubscribe=One-Click"),
        ];
        Answer(shell, shell.UnsubscribeFromSenderCommand.ExecuteAsync(null), confirm: false);
        Assert.Empty(harness.OneClick.Requests);
        Answer(shell, shell.UnsubscribeFromSenderCommand.ExecuteAsync(null));
        Assert.Equal("https://deals.test/unsubscribe/42", Assert.Single(harness.OneClick.Requests).AbsoluteUri);
        Assert.Equal(harness.Localizer["sender.unsubscribe.done"], shell.StatusMessage);

        // A web page only: opened in the browser, once confirmed, never fetched by Shirmail.
        harness.Server.HeaderSections["Offer 3"] = [new HeaderField("List-Unsubscribe", "<https://deals.test/leave>", "List-Unsubscribe: <https://deals.test/leave>")];
        Uri? opened = null;
        shell.OpenWebRequested += (_, page) => opened = page;
        Answer(shell, shell.UnsubscribeFromSenderCommand.ExecuteAsync(null));
        Assert.Equal("https://deals.test/leave", opened?.AbsoluteUri);
        Assert.Single(harness.OneClick.Requests);
        window.Close();
    }

    [AvaloniaFact]
    public void A_message_of_a_mailing_list_shows_unsubscribe_under_its_subject()
    {
        var harness = new UiHarness();
        using var _1 = harness;
        harness.Server["INBOX"].Add("Deals Daily", Sender, "Weekly offer", "Buy now.", UiHarness.Now.AddMinutes(30));
        harness.Server.Lists[Sender] = "<https://deals.test/unsubscribe/42>";
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        // An ordinary message: no button.
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Summary.From?.Address != Sender);
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();
        var button = UiHarness.Find<Button>(window, "UnsubscribeButton");
        Assert.False(button.IsVisible);

        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Summary.Subject == "Weekly offer");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.CanUnsubscribe, "list message loaded");
        UiHarness.Pump();
        Assert.True(button.IsVisible);
        UiHarness.Capture(window, "reading-unsubscribe-button");

        // Pressed: the one-click request goes out once confirmed, without asking the server for the headers again.
        harness.Server.HeaderSections["Weekly offer"] = [];
        Answer(shell, ((System.Windows.Input.ICommand)button.Command!) is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command ? command.ExecuteAsync(null) : Task.CompletedTask);
        Assert.Equal("https://deals.test/unsubscribe/42", Assert.Single(harness.OneClick.Requests).AbsoluteUri);

        // Kept with the cached content: still offered when the message is read again.
        var content = UiHarness.Run(() => harness.MailStore.GetContentAsync(mailbox.SelectedMessage!.Summary.Key, CancellationToken.None));
        Assert.Equal("<https://deals.test/unsubscribe/42>", content!.ListUnsubscribe);
        Assert.True(content.OneClickUnsubscribe);
        window.Close();
    }
}

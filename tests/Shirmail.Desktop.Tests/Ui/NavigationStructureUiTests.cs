// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Shirmail.Application.Accounts;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The main window's lists: one menu for the message rows, folders of other accounts from the keyboard, its listeners.</summary>
public sealed class NavigationStructureUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window) Open(bool secondAccount = false)
    {
        var harness = new UiHarness();
        harness.Server.Add("Clients/Acme", SpecialFolder.None);
        UiHarness.Run(harness.AddAccountAsync);
        if (secondAccount)
        {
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
        }

        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        if (secondAccount)
        {
            UiHarness.Run(() => shell.SyncOtherAccountsAsync(CancellationToken.None));
        }

        return (harness, shell, window);
    }

    [AvaloniaFact]
    public void Message_rows_share_one_menu_that_acts_on_the_row_it_was_opened_on()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        var list = UiHarness.Find<ListBox>(window, "MessageList");
        Grid Owner(int index) => ((ListBoxItem)list.ContainerFromIndex(index)!).GetVisualDescendants().OfType<Grid>().First(g => g.ContextMenu is not null);

        var first = Owner(0);
        var second = Owner(1);
        Assert.Same(first.ContextMenu, second.ContextMenu);

        var menu = second.ContextMenu!;
        menu.Open(second);
        UiHarness.Pump();
        Assert.Same(shell.Mailbox!.Messages[1], menu.DataContext);
        var openWindow = menu.Items.OfType<MenuItem>().First();
        Assert.Same(shell.Mailbox.Messages[1], openWindow.CommandParameter);
        menu.Close();

        menu.Open(first);
        UiHarness.Pump();
        Assert.Same(shell.Mailbox.Messages[0], menu.Items.OfType<MenuItem>().First().CommandParameter);
        menu.Close();

        // The rows hold no hidden preview text (the reading pane shows the message; the accessible name has it).
        Assert.DoesNotContain(list.GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("preview"));
        window.Close();
    }

    [AvaloniaFact]
    public void Folders_of_another_account_unfold_and_fold_with_the_arrow_keys()
    {
        var (harness, shell, window) = Open(secondAccount: true);
        using var _ = harness;
        var other = Assert.Single(shell.AccountsAfter);
        other.ToggleExpandedCommand.Execute(null);
        UiHarness.Pump();
        if (!other.ShowUserFolders)
        {
            other.ToggleUserFoldersCommand.Execute(null);
            UiHarness.Pump();
        }

        var clients = other.UserFolders.Single(f => f.Folder.Path == "Clients");
        Assert.True(clients.HasChildren);
        var row = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("otherFolder") && ReferenceEquals(b.DataContext, clients));
        Assert.True(row.Focus());
        var expanded = clients.IsExpanded;

        window.KeyPress(expanded ? Key.Left : Key.Right, RawInputModifiers.None, expanded ? PhysicalKey.ArrowLeft : PhysicalKey.ArrowRight, null);
        UiHarness.Pump();
        Assert.Equal(!expanded, clients.IsExpanded);

        window.KeyPress(expanded ? Key.Right : Key.Left, RawInputModifiers.None, expanded ? PhysicalKey.ArrowRight : PhysicalKey.ArrowLeft, null);
        UiHarness.Pump();
        Assert.Equal(expanded, clients.IsExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public void Rows_on_screen_stay_put_when_mail_arrives_above_them_even_with_group_headings()
    {
        using var harness = new UiHarness();
        var inbox = harness.Server["INBOX"];
        for (var i = 0; i < 80; i++)
        {
            inbox.Add($"Sender {i}", $"sender{i}@example.org", $"Older {i}", "Body.", UiHarness.Now.AddDays(-2 - (i * 3)), seen: true);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        while (mailbox.LoadMoreCommand.CanExecute(null) && mailbox.Messages.Count < 90)
        {
            var before = mailbox.Messages.Count;
            UiHarness.Run(() => mailbox.LoadMoreCommand.ExecuteAsync(null));
            if (mailbox.Messages.Count == before)
            {
                break;
            }
        }

        mailbox.GroupByPeriod = true;
        UiHarness.Pump();
        var list = UiHarness.Find<ListBox>(window, "MessageList");
        var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        var target = mailbox.Messages[40];
        list.ScrollIntoView(target);
        UiHarness.Pump();
        viewer.Offset = viewer.Offset.WithY(viewer.Offset.Y + 30);
        UiHarness.Pump();
        Assert.True(viewer.Offset.Y > 0);
        Assert.Contains(mailbox.Messages.Take(40), m => m.HasGroupHeader);
        double TopOf(MessageItemViewModel item) => list.ContainerFromItem(item)!.TranslatePoint(default, viewer)!.Value.Y;
        var top = TopOf(target);

        inbox.Add("Newcomer", "new@example.org", "Fresh news", "Hello.", UiHarness.Now);
        UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
        UiHarness.Pump();

        Assert.Equal("Fresh news", mailbox.Messages[0].Subject);
        Assert.InRange(TopOf(target), top - 2, top + 2);
        window.Close();
    }

    [AvaloniaFact]
    public void A_new_shell_replaces_the_one_the_window_listened_to()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        Assert.Same(shell, window.Followed.Shell);
        Assert.Same(shell.Mailbox, window.Followed.Mailbox);

        var next = harness.CreateShell();
        window.DataContext = next;
        UiHarness.Run(() => next.InitializeAsync(CancellationToken.None));
        Assert.Same(next, window.Followed.Shell);
        Assert.Same(next.Mailbox, window.Followed.Mailbox);

        // The former shell's editors no longer open windows here.
        shell.NewMessageCommand.Execute(null);
        UiHarness.Pump();
        Assert.Empty(window.ChildWindows);
        window.Close();
        shell.Dispose();
    }
}

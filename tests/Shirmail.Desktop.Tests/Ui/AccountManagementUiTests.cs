// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Several accounts: a colour per account, the state of each account, the account a
/// message goes out from, and the "Accounts" page (colour, notifications, order).
/// </summary>
public sealed class AccountManagementUiTests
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
            UiHarness.Now.AddMinutes(1)) with { Signature = "Work team" };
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
    public void Accounts_page_saves_the_colour_and_notifications_and_changes_the_order(AppTheme theme)
    {
        var (harness, shell, window, work) = Open(theme);
        using var _ = harness;
        var other = shell.Accounts.Single(a => a.Account.Id == work.Id);

        UiHarness.Run(() => shell.OpenAccountsCommand.ExecuteAsync(other));
        var page = Assert.IsType<AccountsSettingsViewModel>(shell.Overlay);
        Assert.Equal(work.Id, page.SelectedItem!.Account.Id);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ListBox>(window, "AccountsPageList").IsVisible);
        UiHarness.Capture(window, $"accounts-page-{theme.ToString().ToLowerInvariant()}");

        // "Manage" opens the settings of Work.
        page.ManageCommand.Execute(page.SelectedItem);
        UiHarness.WaitUntil(() => shell.Overlay is AccountSettingsViewModel, "account settings");
        var dialog = (AccountSettingsViewModel)shell.Overlay!;
        Assert.Equal(work.Id, dialog.Account.Id);
        Assert.Equal(Account.ColorCount + 1, dialog.ColorChoices.Count);
        Assert.True(dialog.ColorChoices[0].IsSelected);

        // Colour 4 and no notifications, saved: the navigation takes the colour at once, and the
        // dialog goes back to the Accounts page.
        dialog.ChooseColorCommand.Execute(dialog.ColorChoices[4]);
        dialog.NotifyNewMail = false;
        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        var saved = UiHarness.Run(() => harness.Accounts.GetAsync(work.Id, CancellationToken.None))!;
        Assert.Equal(3, saved.ColorIndex);
        Assert.False(saved.NotifyNewMail);
        UiHarness.WaitUntil(() => shell.Accounts.Single(a => a.Account.Id == work.Id).AvatarBrushKey == "Brush.Avatar.3", "colour in the navigation");
        Assert.Same(page, shell.Overlay);

        // Work goes up: first in the navigation.
        UiHarness.WaitUntil(() => page.Items.Single(i => i.Account.Id == work.Id).BrushKey == "Brush.Avatar.3", "page read again");
        page.SelectedItem = page.Items.Single(i => i.Account.Id == work.Id);
        Assert.True(page.MoveUpCommand.CanExecute(null));
        UiHarness.Run(() => page.MoveUpCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.Accounts[0].Account.Id == work.Id, "new order");
        Assert.Equal(work.Id, page.Items[0].Account.Id);
        window.Close();
    }

    [AvaloniaFact]
    public void An_account_dragged_by_its_handle_takes_its_new_place_and_stays_selected()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.OpenAccountsCommand.ExecuteAsync(null));
        var page = Assert.IsType<AccountsSettingsViewModel>(shell.Overlay);
        UiHarness.Pump();
        Assert.NotEqual(work.Id, page.Items[0].Account.Id);

        // The arrow keeps the account selected: it can be moved again at once.
        page.SelectedItem = page.Items.Single(i => i.Account.Id == work.Id);
        UiHarness.Run(() => page.MoveUpCommand.ExecuteAsync(null));
        Assert.Equal(work.Id, page.Items[0].Account.Id);
        Assert.Equal(work.Id, page.SelectedItem?.Account.Id);
        Assert.True(page.MoveDownCommand.CanExecute(null));

        // Work, now first, dragged by its handle below the other account.
        var list = UiHarness.Find<ListBox>(window, "AccountsPageList");
        var handle = list.GetVisualDescendants().OfType<Border>()
            .First(b => b.Name == "DragHandle" && b.DataContext is AccountSettingsItemViewModel { } item && item.Account.Id == work.Id);
        var start = handle.TranslatePoint(new Avalonia.Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), window)!.Value;
        var row = handle.FindAncestorOfType<ListBoxItem>()!;
        var end = start + new Avalonia.Point(0, row.Bounds.Height + 10);
        window.MouseDown(start, Avalonia.Input.MouseButton.Left);
        window.MouseMove(start + new Avalonia.Point(0, 20));
        window.MouseMove(end);
        window.MouseUp(end, Avalonia.Input.MouseButton.Left);
        UiHarness.WaitUntil(() => page.Items[^1].Account.Id == work.Id, "dragged below");
        UiHarness.WaitUntil(() => shell.Accounts[^1].Account.Id == work.Id, "new order saved");
        Assert.Equal(work.Id, page.SelectedItem?.Account.Id);
        window.Close();
    }

    [AvaloniaFact]
    public void Messages_of_all_inboxes_carry_the_colour_of_their_account()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;

        UiHarness.Run(() => shell.ShowAllInboxesCommand.ExecuteAsync(null));
        var fromWork = shell.Mailbox!.Messages.First(m => m.Owner?.Id == work.Id);
        Assert.True(fromWork.ShowAccount);
        Assert.Equal(shell.Accounts.Single(a => a.Account.Id == work.Id).AvatarBrushKey, fromWork.AccountBrushKey);
        UiHarness.Pump();
        Assert.Contains(window.GetVisualDescendantsOf<Border>(), b => b.Name == "AccountStripe" && b.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void An_account_offline_says_so_and_one_click_tries_again()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;
        var other = shell.Accounts.Single(a => a.Account.Id == work.Id);
        Assert.False(other.HasProblem);

        harness.Server.FailWith = ProbeOutcome.Unreachable;
        UiHarness.Run(() => shell.SyncOtherAccountsAsync(CancellationToken.None));
        Assert.Equal(AccountHealth.Offline, other.Health);
        Assert.True(other.HasProblem);
        Assert.Contains("Offline", other.HealthText, StringComparison.Ordinal);
        Assert.Contains("Offline", other.AccessibleName, StringComparison.Ordinal);
        UiHarness.Pump();
        UiHarness.Capture(window, "navigation-account-offline");

        harness.Server.FailWith = null;
        UiHarness.Run(() => shell.FixAccountCommand.ExecuteAsync(other));
        Assert.Equal(AccountHealth.Ok, other.Health);
        Assert.False(other.HasProblem);
        window.Close();
    }

    [AvaloniaFact]
    public void A_message_can_go_out_from_another_account_with_its_signature()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;

        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        Assert.True(compose.CanChooseSender);
        Assert.Equal(2, compose.Senders.Count);
        Assert.NotEqual(work.Id, compose.Account.Id);

        compose.SelectedSender = compose.Senders.Single(s => s.Account.Id == work.Id);
        Assert.Equal(work.Id, compose.Account.Id);
        Assert.Equal(work.Id, compose.CurrentDraft.AccountId);
        Assert.EndsWith("-- \nWork team", compose.Body, StringComparison.Ordinal);
        Assert.Contains("work@example.org", compose.FromText, StringComparison.Ordinal);

        compose.To = "Ada <ada@example.org>";
        compose.Subject = "Depuis Work";
        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));
        var (from, _, _) = Assert.Single(harness.Smtp.Sent);
        Assert.Equal("work@example.org", from);
        window.Close();
    }
}

internal static class VisualExtensions
{
    public static IEnumerable<T> GetVisualDescendantsOf<T>(this Avalonia.Visual root)
        where T : Avalonia.Visual => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>();
}

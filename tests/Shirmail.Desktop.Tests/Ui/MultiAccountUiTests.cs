// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Accounts;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

public sealed class MultiAccountUiTests
{
    private static async Task<Account> AddSecondAsync(UiHarness harness)
    {
        var account = Account.Create(
            new ManualAccountSettings(
                "Work",
                "work@example.org",
                "work",
                new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
                new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect)),
            UiHarness.Now.AddMinutes(1));
        await harness.Accounts.AddAsync(account, CancellationToken.None);
        await harness.Vault.StoreAsync(new SecretKey(account.Id, SecretPurpose.Password), "test-only", CancellationToken.None);
        return account;
    }

    [AvaloniaFact]
    public void Switcher_lists_accounts_with_unread_counts_and_switches()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        Account second = null!;
        UiHarness.Run(async () => second = await AddSecondAsync(harness));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.SyncOtherAccountsAsync(CancellationToken.None));

        Assert.True(shell.HasSeveralAccounts);
        Assert.Equal(["Hélène", "Work"], shell.Accounts.Select(a => a.Label));
        Assert.True(shell.Accounts[0].IsCurrent);
        Assert.Equal("12", shell.Accounts[1].UnreadText);

        UiHarness.Run(() => shell.SelectAccountCommand.ExecuteAsync(shell.Accounts[1]));

        Assert.Equal(second.Id, shell.Mailbox!.Account.Id);
        Assert.True(shell.Accounts[1].IsCurrent);
        Assert.False(shell.Accounts[0].IsCurrent);
        Assert.Equal("W", shell.AccountInitial);
        window.Close();
    }

    [AvaloniaFact]
    public void New_message_and_account_actions_stay_visible_while_the_accounts_scroll()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        UiHarness.Run(async () => await AddSecondAsync(harness));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        window.Height = 520;
        UiHarness.Pump();

        var scroller = UiHarness.Find<Avalonia.Controls.ScrollViewer>(window, "NavigationScroller");
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height, "the accounts must overflow for this test");
        var compose = UiHarness.Find<Avalonia.Controls.Button>(window, "ComposeButton");
        var manage = UiHarness.Find<Avalonia.Controls.Button>(window, "NavManageAccounts");
        var add = UiHarness.Find<Avalonia.Controls.Button>(window, "NavAddAccount");
        var composeTop = compose.TranslatePoint(default, window)!.Value.Y;

        scroller.Offset = new Avalonia.Vector(0, scroller.Extent.Height);
        UiHarness.Pump();

        Assert.Equal(composeTop, compose.TranslatePoint(default, window)!.Value.Y, 0.5);
        foreach (var pinned in new[] { add, manage })
        {
            var bottom = pinned.TranslatePoint(new Avalonia.Point(0, pinned.Bounds.Height), window)!.Value.Y;
            Assert.True(pinned.IsEffectivelyVisible);
            Assert.True(bottom <= window.ClientSize.Height, $"{pinned.Name} must stay inside the window");
            Assert.DoesNotContain(scroller, pinned.GetVisualAncestors());
        }

        UiHarness.Capture(window, "navigation-pinned-bands");
        window.Close();
    }

    [AvaloniaFact]
    public void Removing_an_account_from_settings_asks_first_and_deletes_local_data_only()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        Account second = null!;
        UiHarness.Run(async () => second = await AddSecondAsync(harness));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        Assert.Equal(2, settings.AccountsSection!.Items.Count);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-accounts");
        var work = settings.AccountsSection.Items.Single(i => i.Address == "work@example.org");

        // "Manage" opens the settings of that account; removing it is there.
        settings.AccountsSection.ManageCommand.Execute(work);
        UiHarness.WaitUntil(() => shell.Overlay is AccountSettingsViewModel, "account settings");
        var dialog = (AccountSettingsViewModel)shell.Overlay!;
        Assert.Equal(second.Id, dialog.Account.Id);
        var pending = dialog.RemoveCommand.ExecuteAsync(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "removal confirmation");
        UiHarness.Capture(window, "confirm-remove-account");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);

        Assert.Single(shell.Accounts);
        Assert.Null(UiHarness.Run(() => harness.Accounts.GetAsync(second.Id, CancellationToken.None)));
        Assert.Null(UiHarness.Run(() => harness.Vault.GetAsync(new SecretKey(second.Id, SecretPurpose.Password), CancellationToken.None)));
        Assert.Contains("removed", shell.StatusMessage, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Account_name_and_sent_copy_option_are_editable()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(shell.CurrentAccount));
        var item = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);

        item.DisplayName = "Hélène Dupuis";
        item.SaveSentCopy = false;
        Assert.True(item.HasChanges);
        UiHarness.Run(() => item.SaveCommand.ExecuteAsync(null));

        var stored = UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)).Single();
        Assert.Equal("Hélène Dupuis", stored.DisplayName);
        Assert.False(stored.SaveSentCopy);
        Assert.Null(shell.Overlay);
        window.Close();
    }
}

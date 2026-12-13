// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Sign-in with a provider: address page, browser wait, outcomes, new sign-in in Settings.</summary>
public sealed class OAuthScreenshotTests
{
    private static OAuthAuthorization Authorization(string address) =>
        new(new OAuthTokens("access", DateTimeOffset.UtcNow.AddHours(1), "refresh"), address, "Ada Lovelace");

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "en")]
    [InlineData(AppTheme.Light, "fr")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Dialog_asks_for_the_address_first_and_a_gmail_address_signs_in_with_google(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);

        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        UiHarness.Pump();

        Assert.True(UiHarness.Find<TextBox>(window, "EmailBox").IsFocused);
        Assert.True(UiHarness.Find<TextBox>(window, "PasswordBox").IsEffectivelyVisible);
        Assert.False(UiHarness.Find<StackPanel>(window, "SettingsSection").IsVisible);
        Assert.Equal(harness.Localizer["account.continue"], UiHarness.Find<TextBlock>(window, "PrimaryLabel").Text);
        UiHarness.Capture(window, $"add-account-address-{theme.ToString().ToLowerInvariant()}-{language}");

        dialog.EmailAddress = "ada@gmail.com";
        UiHarness.Pump();
        Assert.False(UiHarness.Find<TextBox>(window, "PasswordBox").IsEffectivelyVisible);
        Assert.True(UiHarness.Find<Grid>(window, "OAuthNotice").IsVisible);
        Assert.False(UiHarness.Find<ToggleButton>(window, "SettingsButton").IsVisible);
        Assert.Equal(harness.Localizer["oauth.signIn.Google"], UiHarness.Find<TextBlock>(window, "PrimaryLabel").Text);
        UiHarness.Capture(window, $"add-account-gmail-{theme.ToString().ToLowerInvariant()}-{language}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Waiting_for_the_browser_can_be_cancelled(AppTheme theme)
    {
        using var harness = new UiHarness(theme: theme);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.EmailAddress = "ada@gmail.com";
        dialog.ContinueCommand.Execute(null);
        UiHarness.Pump();

        Assert.True(dialog.IsSigningIn);
        Assert.Equal("Finish signing in with Google in your web browser…", UiHarness.Find<TextBlock>(window, "SignInStatus").Text);
        Assert.True(UiHarness.Find<Button>(window, "CancelTestButton").IsVisible);
        Assert.False(UiHarness.Find<Button>(window, "SaveButton").IsEffectivelyEnabled);
        Assert.Equal(harness.Localizer["oauth.browser.success"], harness.OAuth.LastPage!.SuccessMessage);
        UiHarness.Capture(window, $"add-account-oauth-waiting-{theme.ToString().ToLowerInvariant()}");

        dialog.CancelRunningCommand.Execute(null);
        UiHarness.WaitUntil(() => !dialog.IsSigningIn, "sign-in cancelled");
        Assert.Equal("Sign-in cancelled.", dialog.SignInText);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Button>(window, "SaveButton").IsEffectivelyEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void Completed_sign_in_adds_the_account_and_closes_the_dialog()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.SignInWithProviderCommand.Execute(OAuthProvider.Google);
        UiHarness.Pump();
        harness.OAuth.Pending.SetResult(Authorization("ada@gmail.com"));
        UiHarness.WaitUntil(() => shell.Overlay is null, "dialog closed after sign-in");

        var account = Assert.Single(UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)));
        Assert.Equal(OAuthProvider.Google, account.OAuthProvider);
        Assert.Equal("ada@gmail.com", account.EmailAddress);
        Assert.Equal("refresh", UiHarness.Run(() => harness.Vault.GetAsync(new SecretKey(account.Id, SecretPurpose.RefreshToken), CancellationToken.None)));
        window.Close();
    }

    [AvaloniaFact]
    public void First_account_signed_in_shows_its_mailbox_without_a_restart()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        Assert.Null(shell.Mailbox);

        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        dialog.SignInWithProviderCommand.Execute(OAuthProvider.Google);
        UiHarness.Pump();
        harness.OAuth.Pending.SetResult(Authorization("ada@gmail.com"));
        UiHarness.WaitUntil(() => shell.Overlay is null, "dialog closed after sign-in");

        UiHarness.WaitUntil(() => shell.Mailbox is { SelectedFolder: not null, Messages.Count: > 0 }, "first synchronization shown");
        Assert.True(UiHarness.Find<ListBox>(window, "SystemFolderList").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Refused_consent_is_explained_in_the_language_of_the_interface()
    {
        using var harness = new UiHarness("fr");
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.SignInWithProviderCommand.Execute(OAuthProvider.Google);
        UiHarness.Pump();
        harness.OAuth.Pending.SetException(new OAuthException(OAuthError.Denied, "test"));
        UiHarness.WaitUntil(() => !dialog.IsSigningIn, "sign-in finished");

        Assert.Equal("L'accès a été refusé sur la page de Google.", dialog.SignInText);
        Assert.Same(dialog, shell.Overlay);
        Assert.Empty(UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)));
        UiHarness.Capture(window, "add-account-oauth-denied-fr");
        window.Close();
    }

    [AvaloniaFact]
    public void Revoked_sign_in_is_reported_and_settings_offer_to_sign_in_again()
    {
        using var harness = new UiHarness();
        var account = Account.CreateOAuth(OAuthProvider.Google, "Ada", "ada@gmail.com", UiHarness.Now);
        UiHarness.Run(() => harness.Accounts.AddAsync(account, CancellationToken.None));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);

        // No refresh token in the vault: the sign-in must be renewed.
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.WaitUntil(() => shell.StatusMessage.Length > 0, "status shown");
        Assert.Equal(harness.Localizer["sync.status.ReauthorizationRequired"], shell.StatusMessage);
        UiHarness.Capture(window, "mailbox-reauthorization-required");

        // The way out from the navigation: the settings of the account, on its connection.
        var navItem = Assert.Single(shell.Accounts);
        UiHarness.WaitUntil(() => navItem.Health == AccountHealth.SignInRequired, "account state");
        UiHarness.Run(() => shell.FixAccountCommand.ExecuteAsync(navItem));
        var item = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        Assert.True(item.IsConnection);
        Assert.True(item.UsesOAuth);
        Assert.False(item.UsesPassword);
        Assert.False(item.CanEditServers);
        Assert.Equal("Signs in with Google.", item.SignInText);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Border>(window, "SignInGroup").IsVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-oauth-account");

        item.ReconnectCommand.Execute(null);
        UiHarness.Pump();
        harness.OAuth.Pending.SetResult(Authorization("someone.else@gmail.com"));
        UiHarness.WaitUntil(() => !item.IsBusy, "first reconnect finished");
        Assert.Equal("You signed in with another account. Sign in with ada@gmail.com.", item.SignInStatus);

        item.ReconnectCommand.Execute(null);
        UiHarness.Pump();
        harness.OAuth.Pending.SetResult(Authorization("ada@gmail.com"));
        UiHarness.WaitUntil(() => !item.IsBusy, "second reconnect finished");
        Assert.Equal("Signed in again. Synchronization will resume.", item.SignInStatus);
        Assert.Equal("refresh", UiHarness.Run(() => harness.Vault.GetAsync(new SecretKey(account.Id, SecretPurpose.RefreshToken), CancellationToken.None)));
        window.Close();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Adding an account from its address: settings found in green, gear, not found, refused password, progress.</summary>
public sealed class AccountDiscoveryUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "en")]
    [InlineData(AppTheme.Light, "fr")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Found_settings_show_in_green_and_the_gear_opens_them_for_a_new_test(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";

        dialog.EmailAddress = "ada@example.org";
        dialog.Password = "pw";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.IsVerified, "settings found and verified");
        UiHarness.Pump();

        Assert.True(UiHarness.Find<Border>(window, "FoundPanel").IsVisible);
        Assert.Equal(harness.Localizer["account.discover.found"], UiHarness.Find<TextBlock>(window, "FoundTitle").Text);
        Assert.Equal("imap.example.org · port 993 · SSL/TLS", UiHarness.Find<TextBlock>(window, "FoundIncoming").Text);
        Assert.Equal("smtp.example.org · port 465 · SSL/TLS", UiHarness.Find<TextBlock>(window, "FoundOutgoing").Text);
        Assert.Contains("example.org", UiHarness.Find<TextBlock>(window, "FoundSource").Text, StringComparison.Ordinal);
        Assert.False(UiHarness.Find<Border>(window, "StatusPanel").IsVisible);
        Assert.False(UiHarness.Find<StackPanel>(window, "SettingsSection").IsVisible);
        Assert.False(UiHarness.Find<ToggleButton>(window, "SettingsButton").IsVisible);
        Assert.Equal(harness.Localizer["account.save"], UiHarness.Find<TextBlock>(window, "PrimaryLabel").Text);
        UiHarness.Capture(window, $"add-account-found-{suffix}");
        Assert.True(UiHarness.Find<Button>(window, "SaveButton").IsFocused, "Enter adds the account found");

        UiHarness.Find<ToggleButton>(window, "FoundSettingsButton").IsChecked = true;
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "SettingsSection").IsVisible);
        Assert.Equal("imap.example.org", UiHarness.Find<TextBox>(window, "IncomingHostBox").Text);
        Assert.Equal("smtp.example.org", UiHarness.Find<TextBox>(window, "OutgoingHostBox").Text);
        Assert.True(UiHarness.Find<Button>(window, "TestButton").IsVisible);
        UiHarness.Capture(window, $"add-account-found-settings-{suffix}");

        // Any change must be tested again: the green panel goes away.
        dialog.IncomingPort = 994;
        UiHarness.Pump();
        Assert.False(dialog.IsVerified);
        Assert.False(UiHarness.Find<Border>(window, "FoundPanel").IsVisible);
        Assert.True(UiHarness.Find<ToggleButton>(window, "SettingsButton").IsVisible);

        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => !shell.HasOverlay, "account added and dialog closed");
        var account = Assert.Single(UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)));
        Assert.Equal("ada@example.org", account.EmailAddress);
        Assert.Equal(994, account.Incoming.Port);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void Gmail_address_can_use_an_app_password_on_google_servers(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";

        Assert.False(UiHarness.Find<StackPanel>(window, "AppPasswordOption").IsVisible);
        dialog.EmailAddress = "ada@gmail.com";
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "AppPasswordOption").IsVisible);
        Assert.False(UiHarness.Find<TextBox>(window, "PasswordBox").IsEffectivelyVisible);
        Assert.False(UiHarness.Find<TextBlock>(window, "AppPasswordHelp").IsEffectivelyVisible);

        UiHarness.Find<CheckBox>(window, "AppPasswordBox").IsChecked = true;
        UiHarness.Pump();
        Assert.True(dialog.UsesAppPassword);
        Assert.Null(dialog.AddressProvider);
        Assert.True(UiHarness.Find<TextBox>(window, "PasswordBox").IsEffectivelyVisible);
        Assert.True(UiHarness.Find<TextBlock>(window, "AppPasswordHelp").IsEffectivelyVisible);
        Assert.True(UiHarness.Find<Button>(window, "AppPasswordPageButton").IsEffectivelyVisible);
        Assert.False(UiHarness.Find<Grid>(window, "OAuthNotice").IsVisible);
        Assert.Equal(harness.Localizer["account.continue"], UiHarness.Find<TextBlock>(window, "PrimaryLabel").Text);

        Uri? opened = null;
        dialog.OpenWebRequested += (_, page) => opened = page;
        dialog.OpenAppPasswordPageCommand.Execute(null);
        Assert.Equal(new Uri("https://myaccount.google.com/apppasswords"), opened);

        dialog.Password = "abcd efgh ijkl mnop";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.IsVerified, "google servers verified with the app password");
        UiHarness.Pump();
        Assert.Equal("imap.gmail.com · port 993 · SSL/TLS", UiHarness.Find<TextBlock>(window, "FoundIncoming").Text);
        Assert.Equal("smtp.gmail.com · port 465 · SSL/TLS", UiHarness.Find<TextBlock>(window, "FoundOutgoing").Text);
        UiHarness.Capture(window, $"add-account-app-password-{suffix}");

        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => !shell.HasOverlay, "account added and dialog closed");
        var account = Assert.Single(UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)));
        Assert.Equal("ada@gmail.com", account.EmailAddress);
        Assert.False(account.UsesOAuth);
        Assert.False(account.SaveSentCopy);
        window.Close();
    }

    [AvaloniaFact]
    public void Unticking_the_app_password_brings_back_the_google_sign_in()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.EmailAddress = "ada@gmail.com";
        dialog.UsesAppPassword = true;
        dialog.UsesAppPassword = false;
        UiHarness.Pump();

        Assert.Equal(Shirmail.Domain.Accounts.OAuthProvider.Google, dialog.AddressProvider);
        Assert.False(UiHarness.Find<TextBox>(window, "PasswordBox").IsEffectivelyVisible);
        Assert.Equal(harness.Localizer["oauth.signIn.Google"], UiHarness.Find<TextBlock>(window, "PrimaryLabel").Text);
        dialog.EmailAddress = "ada@example.org";
        UiHarness.Pump();
        Assert.False(UiHarness.Find<StackPanel>(window, "AppPasswordOption").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Typing_the_address_does_not_make_the_main_button_flicker()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        UiHarness.Settle();
        var label = UiHarness.Find<TextBlock>(window, "PrimaryLabel");

        foreach (var letter in "ada@example.org")
        {
            dialog.EmailAddress += letter;
            UiHarness.Pump();
            Assert.Equal(1d, label.Opacity);
            Assert.Equal(harness.Localizer["account.continue"], label.Text);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Nothing_found_opens_the_technical_settings()
    {
        using var harness = new UiHarness(probe: new ScriptedProbe(ProbeOutcome.Unreachable, ProbeOutcome.Unreachable));
        harness.Lookup.DomainConfig = null;
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.EmailAddress = "ada@example.org";
        dialog.Password = "pw";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.HasDiscovered && !dialog.IsDiscovering, "search finished");
        UiHarness.Pump();

        Assert.False(dialog.IsVerified);
        Assert.True(UiHarness.Find<StackPanel>(window, "SettingsSection").IsVisible);
        Assert.Equal("No settings were found for example.org. Enter the settings given by your provider.", UiHarness.Find<TextBlock>(window, "StatusText").Text);
        Assert.Equal("Add account", UiHarness.Find<TextBlock>(window, "PrimaryLabel").Text);
        UiHarness.Capture(window, "add-account-not-found");
        Assert.True(UiHarness.Find<TextBox>(window, "IncomingHostBox").IsFocused, "the server fields are next");
        window.Close();
    }

    [AvaloniaFact]
    public void Refused_password_is_reported_without_opening_the_settings()
    {
        using var harness = new UiHarness(probe: new ScriptedProbe(ProbeOutcome.AuthenticationFailed, ProbeOutcome.AuthenticationFailed));
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.EmailAddress = "ada@example.org";
        dialog.Password = "wrong";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.HasDiscovered && !dialog.IsDiscovering, "search finished");
        UiHarness.Pump();

        Assert.Equal(harness.Localizer["account.discover.attention"], dialog.StatusText);
        Assert.False(UiHarness.Find<StackPanel>(window, "SettingsSection").IsVisible);
        Assert.True(UiHarness.Find<TextBlock>(window, "IncomingResult").IsVisible);
        Assert.Equal("imap.example.org", dialog.IncomingHost);
        UiHarness.Capture(window, "add-account-password-refused");
        var passwordBox = UiHarness.Find<TextBox>(window, "PasswordBox");
        Assert.True(UiHarness.Find<TextBlock>(window, "PasswordRejected").IsVisible);
        Assert.Contains("error", passwordBox.Classes);
        Assert.True(passwordBox.IsFocused, $"the refused password is ready to be typed again; focus on {(window.FocusManager?.GetFocusedElement() as Avalonia.Controls.Control)?.Name ?? window.FocusManager?.GetFocusedElement()?.ToString() ?? "nothing"}; enabled={passwordBox.IsEffectivelyEnabled}; busy={dialog.IsBusy}; rejected={dialog.IsPasswordRejected}");

        dialog.Password = "another";
        UiHarness.Pump();
        Assert.False(UiHarness.Find<TextBlock>(window, "PasswordRejected").IsVisible);
        Assert.DoesNotContain("error", passwordBox.Classes);
        window.Close();
    }

    [AvaloniaFact]
    public void Search_in_progress_is_shown_and_can_be_cancelled()
    {
        using var harness = new UiHarness();
        harness.Lookup.Gate = new TaskCompletionSource();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.EmailAddress = "ada@example.org";
        dialog.Password = "pw";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.IsDiscovering, "search started");
        UiHarness.Pump();

        Assert.Equal("Looking for your provider's settings…", UiHarness.Find<TextBlock>(window, "DiscoveryStatus").Text);
        Assert.True(UiHarness.Find<Button>(window, "CancelTestButton").IsVisible);
        Assert.False(UiHarness.Find<Button>(window, "SaveButton").IsEffectivelyEnabled);
        Assert.False(UiHarness.Find<TextBox>(window, "EmailBox").IsEffectivelyEnabled);
        Assert.True(UiHarness.Find<ProgressBar>(window, "DiscoveryProgress").IsVisible);
        UiHarness.Capture(window, "add-account-searching");

        dialog.CancelRunningCommand.Execute(null);
        UiHarness.WaitUntil(() => !dialog.IsDiscovering, "search cancelled");
        Assert.Equal("Search cancelled.", dialog.DiscoveryText);
        Assert.False(dialog.HasDiscovered);
        window.Close();
    }

    [AvaloniaFact]
    public void Custom_domain_hosted_by_google_starts_the_google_sign_in()
    {
        using var harness = new UiHarness();
        harness.Lookup.MailExchanger = "aspmx.l.google.com";
        var shell = harness.CreateShell();
        harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.EmailAddress = "ada@example.org";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.IsSigningIn, "Google sign-in started");

        Assert.Equal("Finish signing in with Google in your web browser…", dialog.SignInText);
        dialog.CancelRunningCommand.Execute(null);
        UiHarness.WaitUntil(() => !dialog.IsSigningIn, "sign-in cancelled");
    }

    [AvaloniaFact]
    public void A_google_sign_in_that_does_not_come_back_offers_an_app_password()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.EmailAddress = "ada@gmail.com";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.IsSigningIn, "Google sign-in started");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "AppPasswordFallback").IsEffectivelyVisible);
        Assert.Equal(harness.Localizer["account.appPassword.fallback.waiting"], UiHarness.Find<TextBlock>(window, "AppPasswordFallbackText").Text);
        UiHarness.Capture(window, "add-account-google-fallback");

        UiHarness.Find<Button>(window, "AppPasswordFallbackButton").Command!.Execute(null);
        UiHarness.WaitUntil(() => !dialog.IsSigningIn && dialog.UsesAppPassword, "switched to an app password");
        UiHarness.Pump();

        Assert.True(UiHarness.Find<TextBox>(window, "PasswordBox").IsEffectivelyVisible);
        Assert.Equal(string.Empty, dialog.SignInText);
        Assert.False(dialog.ShowsAppPasswordFallback);
        Assert.True(UiHarness.Find<TextBlock>(window, "AppPasswordHelp").IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_google_refusal_offers_an_app_password()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.EmailAddress = "ada@gmail.com";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.IsSigningIn, "Google sign-in started");
        harness.OAuth.Pending.SetException(new OAuthException(OAuthError.Denied, "The provider refused the authorization (access_denied)."));
        UiHarness.WaitUntil(() => !dialog.IsSigningIn, "sign-in refused");
        UiHarness.Pump();

        Assert.True(dialog.ShowsAppPasswordFallback);
        Assert.Equal(harness.Localizer["account.appPassword.fallback.failed"], UiHarness.Find<TextBlock>(window, "AppPasswordFallbackText").Text);
        UiHarness.Find<Button>(window, "AppPasswordFallbackButton").Command!.Execute(null);
        UiHarness.WaitUntil(() => dialog.UsesAppPassword, "switched to an app password");
        Assert.False(dialog.ShowsAppPasswordFallback);
        window.Close();
    }

    [AvaloniaFact]
    public void A_microsoft_sign_in_explains_the_approval_of_an_organization()
    {
        using var harness = new UiHarness();
        harness.OAuth.Configured.Add(Shirmail.Domain.Accounts.OAuthProvider.Microsoft);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        UiHarness.Pump();
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);

        dialog.EmailAddress = "ada@outlook.com";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.IsSigningIn, "Microsoft sign-in started");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<TextBlock>(window, "MicrosoftApprovalHint").IsEffectivelyVisible);
        Assert.False(dialog.ShowsAppPasswordFallback);
        UiHarness.Capture(window, "add-account-microsoft-approval-hint");

        harness.OAuth.Pending.SetException(new OAuthException(OAuthError.AdminApprovalRequired, "The provider refused the authorization (consent_required)."));
        UiHarness.WaitUntil(() => !dialog.IsSigningIn, "sign-in refused");
        UiHarness.Pump();
        Assert.False(UiHarness.Find<TextBlock>(window, "MicrosoftApprovalHint").IsVisible);
        Assert.Equal(harness.Localizer.Format("oauth.error.AdminApprovalRequired", ("provider", "Microsoft")), dialog.SignInText);
        window.Close();
    }
}

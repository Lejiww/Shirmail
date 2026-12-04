// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The welcome screen, at start while no account exists: provider first, then the usual account form.</summary>
public sealed class WelcomeUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "en")]
    [InlineData(AppTheme.Light, "fr")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_first_start_welcomes_and_leads_to_the_first_account(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme) { ShowsWelcome = true };
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Pump();

        var welcome = Assert.IsType<WelcomeViewModel>(shell.Overlay);
        Assert.True(UiHarness.Find<Button>(window, "WelcomeGoogleButton").IsVisible);
        Assert.True(UiHarness.Find<Button>(window, "WelcomeGoogleButton").IsFocused);
        Assert.Equal(language == "fr" ? "Bienvenue dans Shirmail" : "Welcome to Shirmail", UiHarness.Find<TextBlock>(window, "WelcomeTitle").Text);
        UiHarness.Run(() => Task.Delay(350)); // the card's arrival
        UiHarness.Pump();
        UiHarness.Capture(window, $"welcome-{theme.ToString().ToLowerInvariant()}-{language}");

        // Another address: the account form; closed without an account, back to the welcome screen.
        UiHarness.Find<Button>(window, "WelcomeOtherButton").Command!.Execute(FirstAccountChoice.OtherAddress);
        UiHarness.Pump();
        var form = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        form.CloseCommand.Execute(null);
        UiHarness.Pump();
        Assert.IsType<WelcomeViewModel>(shell.Overlay);

        // "Later": the empty window, with its own "Add account".
        Assert.IsType<WelcomeViewModel>(shell.Overlay).LaterCommand.Execute(null);
        UiHarness.Pump();
        Assert.Null(shell.Overlay);
        Assert.True(UiHarness.Find<Button>(window, "WelcomeAddAccountButton").IsVisible);
        _ = welcome;
        window.Close();
    }

    [AvaloniaFact]
    public void A_provider_starts_its_sign_in_and_the_language_can_be_changed_first()
    {
        using var harness = new UiHarness() { ShowsWelcome = true };
        harness.OAuth.Configured.Add(Shirmail.Domain.Accounts.OAuthProvider.Microsoft);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var welcome = Assert.IsType<WelcomeViewModel>(shell.Overlay);

        welcome.SelectedLanguage = welcome.Languages.Single(l => l.Code == "fr");
        UiHarness.Pump();
        Assert.Equal("fr", harness.Localizer.CurrentLanguage);
        Assert.Equal("Bienvenue dans Shirmail", UiHarness.Find<TextBlock>(window, "WelcomeTitle").Text);

        welcome.ChooseCommand.Execute(FirstAccountChoice.Microsoft);
        UiHarness.Pump();
        var form = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        Assert.True(form.IsSigningIn);
        harness.OAuth.Pending.SetResult(new Shirmail.Application.Accounts.OAuthAuthorization(new Shirmail.Application.Accounts.OAuthTokens("access", DateTimeOffset.UtcNow.AddHours(1), "refresh"), "ada@outlook.com", "Ada Lovelace"));
        UiHarness.WaitUntil(() => shell.HasAccounts && shell.Overlay is null, "first account added");
        window.Close();
    }

    [AvaloniaFact]
    public void With_an_account_the_welcome_screen_does_not_open()
    {
        using var harness = new UiHarness() { ShowsWelcome = true };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        Assert.Null(shell.Overlay);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Add_account_chooses_the_provider_first_on_the_same_screen(AppTheme theme)
    {
        using var harness = new UiHarness(theme: theme) { ShowsWelcome = true };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        UiHarness.Find<Button>(window, "NavAddAccount").Command!.Execute(null);
        UiHarness.Pump();
        var chooser = Assert.IsType<WelcomeViewModel>(shell.Overlay);
        Assert.True(chooser.IsAnotherAccount);
        Assert.False(chooser.HasSeveralLanguages);
        Assert.True(UiHarness.Find<TextBlock>(window, "AnotherAccountTitle").IsVisible);
        Assert.False(UiHarness.Find<TextBlock>(window, "FirstAccountTitle").IsVisible);
        Assert.True(UiHarness.Find<Button>(window, "WelcomeCancelButton").IsVisible);
        UiHarness.Run(() => Task.Delay(350));
        UiHarness.Pump();
        UiHarness.Capture(window, $"add-account-chooser-{theme.ToString().ToLowerInvariant()}");

        // The address form, then back to the choice; "Cancel" closes it.
        chooser.ChooseCommand.Execute(FirstAccountChoice.OtherAddress);
        UiHarness.Pump();
        Assert.IsType<AddAccountViewModel>(shell.Overlay).CloseCommand.Execute(null);
        UiHarness.Pump();
        Assert.IsType<WelcomeViewModel>(shell.Overlay).LaterCommand.Execute(null);
        UiHarness.Pump();
        Assert.Null(shell.Overlay);
        window.Close();
    }
}

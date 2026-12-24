// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Settings of one account: opened from the account's menu in the navigation, its name in the
/// menu, its connection tested before it is saved, and nothing lost by mistake.
/// </summary>
public sealed class AccountSettingsUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, Account Work) Open(AppTheme theme = AppTheme.Light, IMailServerProbe? probe = null)
    {
        var harness = new UiHarness(theme: theme, probe: probe);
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
        return (harness, shell, window, work);
    }

    [AvaloniaFact]
    public void The_menu_of_each_account_opens_the_settings_of_that_account_only()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;

        // The account shown: its header in the navigation.
        var header = UiHarness.Find<Button>(window, "CurrentAccountHeader");
        header.ContextMenu!.Open(header);
        UiHarness.Pump();
        var entry = header.ContextMenu.Items.OfType<MenuItem>().First();
        Assert.Equal("CurrentAccountMenuSettings", entry.Name);
        Assert.Equal("Settings…", entry.Header);
        Assert.NotNull(entry.Command);
        header.ContextMenu.Close();
        UiHarness.Run(() => ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)entry.Command!).ExecuteAsync(entry.CommandParameter));
        var dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        Assert.Equal(shell.CurrentAccount!.Account.Id, dialog.Account.Id);
        dialog.CloseCommand.Execute(null);
        UiHarness.Pump();
        Assert.Null(shell.Overlay);

        // Another account: its section header.
        var other = shell.Accounts.Single(a => a.Account.Id == work.Id);
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(other));
        dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        Assert.Equal(work.Id, dialog.Account.Id);
        Assert.Equal("work@example.org", dialog.Address);
        Assert.True(dialog.IsGeneral);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void The_name_in_the_menu_is_its_own_and_the_sender_name_does_not_change(AppTheme theme)
    {
        var (harness, shell, window, work) = Open(theme);
        using var _ = harness;
        var suffix = theme.ToString().ToLowerInvariant();
        var other = shell.Accounts.Single(a => a.Account.Id == work.Id);

        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(other));
        var dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        Assert.Equal("Work", dialog.MenuNamePlaceholder);
        dialog.MenuName = "Pro";
        Assert.Equal("Pro", dialog.Title);
        Assert.True(dialog.HasChanges);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<TextBox>(window, "MenuNameBox").IsVisible);
        UiHarness.Capture(window, $"account-settings-general-{suffix}");

        dialog.Show(AccountSettingsSection.Writing);
        UiHarness.Pump();
        UiHarness.Capture(window, $"account-settings-writing-{suffix}");
        dialog.Show(AccountSettingsSection.Connection);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<TextBox>(window, "IncomingHostBox").IsVisible);
        UiHarness.Capture(window, $"account-settings-connection-{suffix}");

        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        Assert.Null(shell.Overlay);
        var saved = UiHarness.Run(() => harness.Accounts.GetAsync(work.Id, CancellationToken.None))!;
        Assert.Equal("Pro", saved.MenuName);
        Assert.Equal("Work", saved.DisplayName);
        UiHarness.WaitUntil(() => shell.Accounts.Single(a => a.Account.Id == work.Id).Label == "Pro", "name in the navigation");
        Assert.Contains("saved", shell.StatusMessage, StringComparison.Ordinal);

        // A message from it still goes out as "Work".
        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        compose.SelectedSender = compose.Senders.Single(s => s.Account.Id == work.Id);
        Assert.Contains("Work", compose.FromText, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void New_servers_are_saved_only_after_both_servers_accepted_them()
    {
        var probe = new SwitchProbe();
        var (harness, shell, window, work) = Open(probe: probe);
        using var _ = harness;
        var other = shell.Accounts.Single(a => a.Account.Id == work.Id);
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(other));
        var dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        Assert.True(dialog.CanEditServers);
        Assert.False(dialog.ConnectionChanged);

        // StartTLS on the outgoing side: the default port follows.
        dialog.OutgoingSecurity = dialog.SecurityOptions.Single(o => o.Value == TransportSecurity.StartTls);
        Assert.Equal(587, dialog.OutgoingPort);
        dialog.IncomingHost = "mail.example.net";
        Assert.True(dialog.ConnectionChanged);

        // The server refuses: nothing is saved, the Connection tab says why.
        dialog.Show(AccountSettingsSection.General);
        probe.Outcome = ProbeOutcome.AuthenticationFailed;
        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        Assert.Same(dialog, shell.Overlay);
        Assert.True(dialog.IsConnection);
        Assert.True(dialog.TestFailed);
        Assert.Contains("rejected", dialog.IncomingResultText, StringComparison.Ordinal);
        Assert.Equal(harness.Localizer["accountSettings.notSaved"], dialog.StatusText);
        Assert.Equal("imap.example.org", UiHarness.Run(() => harness.Accounts.GetAsync(work.Id, CancellationToken.None))!.Incoming.Host);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Border>(window, "TestResultPanel").IsVisible);
        UiHarness.Capture(window, "account-settings-connection-failed");

        // Tested alone, then saved: both servers accept.
        probe.Outcome = ProbeOutcome.Success;
        UiHarness.Run(() => dialog.TestConnectionCommand.ExecuteAsync(null));
        Assert.True(dialog.TestPassed);
        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        Assert.Null(shell.Overlay);
        var saved = UiHarness.Run(() => harness.Accounts.GetAsync(work.Id, CancellationToken.None))!;
        Assert.Equal("mail.example.net", saved.Incoming.Host);
        Assert.Equal(new ServerEndpoint("smtp.example.org", 587, TransportSecurity.StartTls), saved.Outgoing);
        window.Close();
    }

    [AvaloniaFact]
    public void Closing_with_unsaved_changes_asks_first()
    {
        var (harness, shell, window, work) = Open();
        using var _ = harness;
        var other = shell.Accounts.Single(a => a.Account.Id == work.Id);
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(other));
        var dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        dialog.Signature = "Draft signature";

        // Escape: the question; "Cancel" keeps the dialog and what was typed.
        shell.CloseOverlayCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "discard question");
        shell.CloseOverlayCommand.Execute(null);
        UiHarness.WaitUntil(() => ReferenceEquals(shell.Overlay, dialog), "back to the dialog");
        Assert.Equal("Draft signature", dialog.Signature);

        // Closed again and discarded: nothing saved.
        dialog.CloseCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "discard question again");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.Overlay is null, "dialog closed");
        Assert.Equal(string.Empty, UiHarness.Run(() => harness.Accounts.GetAsync(work.Id, CancellationToken.None))!.Signature);
        window.Close();
    }

    /// <summary>A connection test whose answer the test chooses.</summary>
    private static readonly ServerCertificateInfo Renewed = new(
        "CN=imap.example.org", "CN=imap.example.org", UiHarness.Now.AddDays(-1), UiHarness.Now.AddYears(1), new string('B', 64));

    /// <summary>A server of one's own renews its certificate: mail stops until the user looks at the new one and trusts it here.</summary>
    [AvaloniaFact]
    public void A_renewed_certificate_is_shown_and_saved_only_once_it_is_trusted()
    {
        var (harness, shell, window, work) = Open(probe: new ScriptedProbe(ProbeOutcome.CertificateRejected, ProbeOutcome.Success, Renewed));
        using var _ = harness;
        UiHarness.Run(() => harness.Accounts.UpdateAsync(work with { Incoming = work.Incoming.WithPinnedCertificate(new string('A', 64)) }, CancellationToken.None));
        UiHarness.Run(() => shell.OpenAccountSettingsAsync(work.Id, AccountSettingsSection.Connection));
        var dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        Assert.Empty(dialog.CertificatePrompts);

        // The test says why, and asks; nothing is trusted, so there is nothing to save.
        UiHarness.Run(() => dialog.TestConnectionCommand.ExecuteAsync(null));
        Assert.True(dialog.TestFailed);
        var prompt = Assert.Single(dialog.CertificatePrompts);
        Assert.Equal(ServerRole.Incoming, prompt.Role);
        Assert.StartsWith("BB:BB:", prompt.Fingerprint, StringComparison.Ordinal);
        Assert.False(prompt.IsTrusted);
        Assert.False(dialog.HasChanges);
        UiHarness.Settle(100);
        Assert.True(UiHarness.Find<CertificatePromptsView>(window, "AccountCertificatePrompts").IsEffectivelyVisible);
        UiHarness.Capture(window, "account-settings-certificate");

        prompt.IsTrusted = true;
        Assert.True(dialog.HasChanges);
        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        Assert.Null(shell.Overlay);
        var saved = UiHarness.Run(() => harness.Accounts.GetAsync(work.Id, CancellationToken.None))!;
        Assert.Equal(Renewed.Sha256Fingerprint, saved.Incoming.PinnedCertificateSha256);
        Assert.Null(saved.Outgoing.PinnedCertificateSha256);
        window.Close();
    }

    [AvaloniaFact]
    public void A_certificate_trusted_for_a_server_is_not_trusted_for_another_one()
    {
        var (harness, shell, window, work) = Open(probe: new ScriptedProbe(ProbeOutcome.CertificateRejected, ProbeOutcome.Success, Renewed));
        using var _ = harness;
        UiHarness.Run(() => shell.OpenAccountSettingsAsync(work.Id, AccountSettingsSection.Connection));
        var dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        UiHarness.Run(() => dialog.TestConnectionCommand.ExecuteAsync(null));
        Assert.Single(dialog.CertificatePrompts).IsTrusted = true;

        dialog.IncomingHost = "imap.example.net";
        Assert.Empty(dialog.CertificatePrompts);
        Assert.False(dialog.HasCertificatePrompts);
        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        Assert.Same(dialog, shell.Overlay);
        Assert.Null(UiHarness.Run(() => harness.Accounts.GetAsync(work.Id, CancellationToken.None))!.Incoming.PinnedCertificateSha256);
        window.Close();
    }

    private sealed class SwitchProbe : IMailServerProbe
    {
        public ProbeOutcome Outcome { get; set; } = ProbeOutcome.Success;

        public Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => Task.FromResult(new ProbeResult(Outcome));

        public Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) => Task.FromResult(new ProbeResult(Outcome));
    }

    [AvaloniaFact]
    public void The_signature_is_written_formatted_with_a_logo_and_new_messages_get_it()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var account = shell.CurrentAccount!.Account;
        var support = new Shirmail.Desktop.Services.HtmlEditorSupport(true, "file:///editor/editor.html", Path.GetTempPath());
        var dialog = new AccountSettingsViewModel(account, harness.ManageAccounts, harness.Connection, harness.SignIn, shell, harness.Localizer, () => Task.CompletedTask, editor: support);
        var editor = dialog.SignatureEditor!;
        Assert.True(dialog.IsSignatureFormatted);

        editor.OnEditorChanged("<p></p>", string.Empty); // the editor shows the empty signature: not a change
        Assert.False(dialog.HasChanges);
        const string Logo = "<img src=\"data:image/png;base64,iVBORw0KGgo=\">";
        editor.OnEditorChanged("<p><strong>Hélène</strong></p><p>Sales</p>" + Logo + "<script>x()</script>", "Hélène\n\nSales");
        Assert.True(dialog.HasChanges);

        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));

        var saved = UiHarness.Run(() => harness.Accounts.GetAsync(account.Id, CancellationToken.None))!;
        Assert.Equal("<p><strong>Hélène</strong></p><p>Sales</p>" + Logo, saved.SignatureHtml);
        Assert.Equal("Hélène\n\nSales", saved.Signature);
        var draft = harness.Composer.CreateNew(saved);
        Assert.Contains("<strong>Hélène</strong>", draft.HtmlBody, StringComparison.Ordinal);
        Assert.Contains(Logo, draft.HtmlBody, StringComparison.Ordinal);
        Assert.EndsWith("-- \nHélène\n\nSales", draft.Body, StringComparison.Ordinal);

        // Too large: refused, said, and the Writing tab shown.
        editor.OnEditorChanged(editor.Html, editor.Text); // the saved signature shown again
        Assert.False(dialog.HasChanges);
        editor.OnEditorChanged("<img src=\"data:image/png;base64," + new string('A', Account.MaxSignatureHtmlLength) + "\">", string.Empty);
        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        Assert.Equal("The signature is too large (1 MB at most, images included): use a smaller image.", dialog.StatusText);
        Assert.True(dialog.IsWriting);
    }
}

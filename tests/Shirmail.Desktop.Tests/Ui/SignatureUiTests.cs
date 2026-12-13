// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>A signature set in the account settings is added to new messages at once, and sent with them.</summary>
public sealed class SignatureUiTests
{
    [AvaloniaFact]
    public void A_signature_saved_in_settings_is_in_the_next_new_message_and_in_what_is_sent()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        // The settings of the account, "Writing" tab, hold its signature.
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(shell.CurrentAccount));
        var account = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        account.Show(AccountSettingsSection.Writing);
        account.Signature = "Hélène Dupuis\nStudio Horizon";
        UiHarness.Pump();
        Assert.True(UiHarness.Find<TextBox>(window, "SignatureBox").IsVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-signature");
        UiHarness.Run(() => account.SaveCommand.ExecuteAsync(null));
        Assert.Null(shell.Overlay);
        UiHarness.Pump();

        // Without a restart: the next new message has it, under the place where one types.
        shell.NewMessageCommand.Execute(null);
        var compose = Assert.Single(shell.ComposeWindows).Compose;
        Assert.EndsWith("-- \nHélène Dupuis\nStudio Horizon", compose.Body, StringComparison.Ordinal);
        compose.To = "Ada <ada@example.org>";
        compose.Subject = "Bonjour";
        UiHarness.Run(() => compose.SendCommand.ExecuteAsync(null));

        var (_, _, mime) = Assert.Single(harness.Smtp.Sent);
        Assert.Contains("Studio Horizon", System.Text.Encoding.UTF8.GetString(mime), StringComparison.Ordinal);
        window.Close();
    }
}

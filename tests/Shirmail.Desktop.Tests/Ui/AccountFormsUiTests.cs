// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The server fields shared by "Add an account" and the settings of an account, and their pictures.</summary>
public sealed class AccountFormsUiTests
{
    [AvaloniaFact]
    public void A_search_for_an_address_changed_meanwhile_is_dropped()
    {
        using var harness = new UiHarness();
        harness.Lookup.Gate = new TaskCompletionSource();
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        dialog.EmailAddress = "ada@example.org";
        dialog.Password = "pw";
        dialog.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => dialog.IsDiscovering, "search started");

        dialog.EmailAddress = "bob@example.net";
        harness.Lookup.Gate.SetResult();
        UiHarness.WaitUntil(() => !dialog.IsDiscovering, "search over");

        Assert.False(dialog.HasDiscovered);
        Assert.Equal(string.Empty, dialog.IncomingHost);
        Assert.Equal(string.Empty, dialog.DiscoveryText);
        window.Close();
    }

    [AvaloniaFact]
    public void A_port_outside_1_to_65535_is_never_kept()
    {
        Assert.Equal(993, ServerSettingsForm.ToPort(993m));
        Assert.Equal(0, ServerSettingsForm.ToPort(null));
        Assert.Equal(0, ServerSettingsForm.ToPort(0m));
        Assert.Equal(0, ServerSettingsForm.ToPort(-5m));
        Assert.Equal(0, ServerSettingsForm.ToPort(70000m));
        Assert.Equal(0, ServerSettingsForm.ToPort(993.5m));
        Assert.Equal(65535, ServerSettingsForm.ToPort(65535m));

        using var harness = new UiHarness();
        using var dialog = harness.CreateAddAccount();
        dialog.EmailAddress = "ada@example.org";
        dialog.IncomingHost = "imap.example.org";
        dialog.IncomingPort = -993;
        Assert.Equal(0, dialog.BuildSettings().Incoming.Port);
    }

    [AvaloniaFact]
    public void An_empty_port_takes_the_default_of_the_security_chosen_in_both_forms()
    {
        var security = ServerSettingsForm.SecurityOptions(TestLanguages.CreateLocalizer("en"));
        Assert.Equal(143m, ServerSettingsForm.SwapDefaultPort(ServerRole.Incoming, security[0], security[1], null));
        Assert.Equal(143m, ServerSettingsForm.SwapDefaultPort(ServerRole.Incoming, security[0], security[1], 993m));
        Assert.Equal(1993m, ServerSettingsForm.SwapDefaultPort(ServerRole.Incoming, security[0], security[1], 1993m));
        Assert.Equal(587m, ServerSettingsForm.SwapDefaultPort(ServerRole.Outgoing, security[0], security[1], 465m));

        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(shell.CurrentAccount));
        var settings = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        settings.IncomingPort = null;
        settings.IncomingSecurity = settings.SecurityOptions.Single(o => o.Value == TransportSecurity.StartTls);
        Assert.Equal(143m, settings.IncomingPort);
        window.Close();
    }

    [AvaloniaFact]
    public void Choosing_another_picture_does_not_decode_the_images_again()
    {
        using var harness = new UiHarness();
        harness.PictureSource.DomainIcon = AccountPictureUiTests.SquarePng(Colors.SteelBlue);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(shell.CurrentAccount));
        var dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        UiHarness.WaitUntil(() => dialog.PreviewPicture is not null, "previews read");
        var icon = dialog.PictureOptions.Single(o => o.Kind == AccountPictureKind.DomainIcon);
        var image = icon.Image;
        Assert.NotNull(image);

        dialog.ChoosePictureCommand.Execute(dialog.PictureOptions.Single(o => o.Kind == AccountPictureKind.Letter));
        dialog.ChoosePictureCommand.Execute(icon);

        Assert.Same(image, icon.Image);
        Assert.Same(image, dialog.PreviewPicture);
        window.Close();
    }
}

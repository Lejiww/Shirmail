// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>A search also looks on the server, on demand, for the messages not downloaded yet.</summary>
public sealed class ServerSearchUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void A_message_only_on_the_server_is_found_kept_and_opened(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        harness.Server["Spam"].Add("Maître Dupont", "dupont@notaires.test", "Acte de vente", "L'acte notarié est prêt.", UiHarness.Now.AddDays(-400), seen: true);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        var suffix = $"{theme.ToString().ToLowerInvariant()}-{language}";

        mailbox.SearchText = "notarié";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        UiHarness.Pump();
        Assert.Empty(mailbox.Messages);
        Assert.True(UiHarness.Find<Border>(window, "ServerSearchBar").IsVisible);
        Assert.Equal(harness.Localizer["search.server.invite"], mailbox.ServerSearchText);
        UiHarness.Capture(window, $"search-server-invite-{suffix}");

        UiHarness.Run(() => mailbox.SearchServerCommand.ExecuteAsync(null));
        UiHarness.Pump();
        var found = Assert.Single(mailbox.Messages);
        Assert.Equal("Acte de vente", found.Summary.Subject);
        Assert.Equal(harness.Localizer.Plural("search.server.added", 1), mailbox.ServerSearchText);
        UiHarness.Capture(window, $"search-server-found-{suffix}");

        // Again: everything is already here.
        UiHarness.Run(() => mailbox.SearchServerCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["search.server.nothingNew"], mailbox.ServerSearchText);

        // It opens like any message, and stays out of the Spam folder's own list (no gap in it).
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "found message opened");
        Assert.Contains("acte notarié", mailbox.Reading.Content?.PlainText ?? string.Empty, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Nothing_on_the_server_is_said_too()
    {
        using var harness = new UiHarness();
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        mailbox.SearchText = "zzzunknownword";
        UiHarness.Run(() => mailbox.RunSearchAsync(CancellationToken.None));
        UiHarness.Run(() => mailbox.SearchServerCommand.ExecuteAsync(null));
        Assert.Equal(harness.Localizer["search.server.none"], mailbox.ServerSearchText);
        Assert.False(mailbox.IsSearchingServer);
        window.Close();
    }
}

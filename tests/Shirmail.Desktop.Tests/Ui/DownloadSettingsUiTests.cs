// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The download settings decide what is downloaded ahead, and apply without a restart.</summary>
public sealed class DownloadSettingsUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, Window Window) Start(Func<UserPreferences, UserPreferences> settings, int messages = 6)
    {
        var harness = new UiHarness();
        harness.Session.Current = settings(harness.Session.Current);
        var clients = harness.Server["Clients"];
        for (var i = 0; i < messages; i++)
        {
            clients.Add($"Client {i}", $"client{i}@example.org", $"Order {i}", $"Order body {i}.", UiHarness.Now.AddHours(-i), seen: true);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static void OpenClients(ShellViewModel shell, int messages = 6)
    {
        var mailbox = shell.Mailbox!;
        mailbox.SelectedFolder = mailbox.UserFolders.First(f => f.Folder.Path == "Clients");
        UiHarness.WaitUntil(() => mailbox.Messages.Count == messages, "folder synchronized");
        for (var i = 0; i < 40; i++)
        {
            UiHarness.Pump();
            Thread.Sleep(5);
        }
    }

    [AvaloniaTheory]
    [InlineData(false, DownloadAheadScope.InboxAndOpenedFolders)]
    [InlineData(true, DownloadAheadScope.Inbox)]
    public void An_opened_folder_is_not_downloaded_ahead_when_the_settings_say_so(bool downloadAhead, DownloadAheadScope scope)
    {
        var (harness, shell, window) = Start(p => p with { DownloadAhead = downloadAhead, DownloadAheadScope = scope });
        using (harness)
        {
            OpenClients(shell);
            Assert.Empty(harness.Server.ContentFetches("Clients"));
            if (!downloadAhead)
            {
                Assert.Empty(harness.Server.ContentFetches("INBOX"));
            }

            window.Close();
        }
    }

    [AvaloniaFact]
    public void Only_the_number_of_messages_set_is_downloaded_ahead_and_a_change_applies_at_once()
    {
        var (harness, shell, window) = Start(p => p with { DownloadAheadCount = 10 }, messages: 15);
        using (harness)
        {
            OpenClients(shell, 15);
            var account = shell.Mailbox!.Account.Id;
            UiHarness.WaitUntil(() => shell.FolderPrefetch(account) is not null, "folder download ahead started");
            UiHarness.Run(() => shell.FolderPrefetch(account)!);
            Assert.Equal(10, harness.Server.ContentFetches("Clients").Count);

            // Loading more or refreshing never walks back through the history: still the 10 newest.
            UiHarness.Run(() => shell.Mailbox!.LoadMoreCommand.ExecuteAsync(null));
            UiHarness.Run(() => shell.Mailbox!.LoadFirstPageAsync(CancellationToken.None));
            if (shell.FolderPrefetch(account) is { } again)
            {
                UiHarness.Run(() => again);
            }

            Assert.Equal(10, harness.Server.ContentFetches("Clients").Count);

            harness.Session.Current = harness.Session.Current with { DownloadAhead = false };
            harness.Server["Clients"].Add("Late", "late@example.org", "Late order", "Late body.", UiHarness.Now, seen: true);
            UiHarness.Run(() => shell.SyncNowCommand.ExecuteAsync(null));
            UiHarness.Pump();
            Assert.Equal(16, shell.Mailbox!.Messages.Count);
            Assert.Equal(10, harness.Server.ContentFetches("Clients").Count);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_settings_screen_offers_the_download_settings_with_their_defaults()
    {
        using var harness = new UiHarness();
        using var settings = harness.CreateSettings();

        Assert.True(settings.DownloadAhead);
        Assert.Equal(DownloadAheadScope.InboxAndOpenedFolders, settings.SelectedDownloadScope!.Value);
        Assert.Equal("50 newest messages", settings.SelectedDownloadCount!.Label);
        Assert.Equal("1 MB", settings.SelectedDownloadSize!.Label);
        Assert.Equal("256 KB", settings.DownloadSizeOptions[0].Label);
        Assert.Equal("2 at a time", settings.SelectedDownloadParallelism!.Label);
        Assert.Equal("500 newest messages", settings.SelectedSyncWindow!.Label);

        settings.SelectedSyncWindow = settings.SyncWindowOptions.First(o => o.Value == 2000);
        settings.SelectedDownloadParallelism = settings.DownloadParallelismOptions.First(o => o.Value == 3);
        Assert.Equal(2000, harness.Session.Current.SyncWindow);
        Assert.Equal(3, harness.Session.Current.DownloadAheadParallelism);
    }

    [AvaloniaTheory]
    [InlineData("en", AppTheme.Light)]
    [InlineData("fr", AppTheme.Dark)]
    public void The_download_section_is_readable_in_both_themes(string language, AppTheme theme)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        (shell.OpenedSettings!).Show(SettingsSection.Downloads);
        UiHarness.Pump();

        UiHarness.Find<ComboBox>(window, "SyncWindowBox").BringIntoView();
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ComboBox>(window, "DownloadCountBox").IsEffectivelyEnabled);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-downloads-{language}-{theme.ToString().ToLowerInvariant()}");

        // Turned off: the download-ahead choices are disabled; the first synchronization window stays.
        (shell.OpenedSettings!).DownloadAhead = false;
        UiHarness.Pump();
        Assert.False(UiHarness.Find<ComboBox>(window, "DownloadCountBox").IsEffectivelyEnabled);
        Assert.True(UiHarness.Find<ComboBox>(window, "SyncWindowBox").IsEffectivelyEnabled);
        window.Close();
    }
}

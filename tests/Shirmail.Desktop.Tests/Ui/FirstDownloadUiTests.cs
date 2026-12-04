// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// First download of an account just added: the folders, then each page of the inbox, appear as soon
/// as they are saved, with a small progress card that blocks nothing; no "no messages" meanwhile.
/// </summary>
public sealed class FirstDownloadUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void First_download_shows_folders_then_messages_page_by_page(AppTheme theme)
    {
        using var harness = new UiHarness(theme: theme);
        for (var i = 0; i < 40; i++)
        {
            harness.Server["INBOX"].Add("Bulk", "bulk@example.org", $"Bulk {i}", "Body.", UiHarness.Now.AddDays(-20).AddMinutes(-i));
        }

        var total = harness.Server["INBOX"].Messages.Count;
        using var gate = new SemaphoreSlim(0);
        harness.Server.FetchGate = gate;
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));

        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        dialog.SignInWithProviderCommand.Execute(Shirmail.Domain.Accounts.OAuthProvider.Google);
        UiHarness.Pump();
        harness.OAuth.Pending.SetResult(new OAuthAuthorization(new OAuthTokens("access", DateTimeOffset.UtcNow.AddHours(1), "refresh"), "ada@gmail.com", "Ada Lovelace"));

        // Folders saved, no message yet: the navigation is there, the card says what is going on.
        // Each step reaches the window through the dispatcher, after the state it follows: its text is waited for.
        var text = UiHarness.Find<TextBlock>(window, "FirstDownloadText");
        UiHarness.WaitUntil(() => shell.Mailbox is { SystemFolders.Count: > 0 } && shell.Overlay is null && text.Text == "Getting your folders…", "folders shown");
        var mailbox = shell.Mailbox!;
        UiHarness.Pump();
        Assert.True(UiHarness.Find<Border>(window, "FirstDownloadCard").IsVisible);
        Assert.False(UiHarness.Find<TextBlock>(window, "EmptyFolderText").IsVisible);
        Assert.Equal("Inbox", mailbox.Title);
        Assert.False(UiHarness.Find<Border>(window, "UnreadPill").IsVisible);
        UiHarness.Capture(window, $"first-download-folders-{theme.ToString().ToLowerInvariant()}");

        // First page: the newest messages are listed while the rest downloads.
        gate.Release();
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 25 && text.Text == $"Downloading your messages: 25 of {total}", "first page shown");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<TextBlock>(window, "FirstDownloadHint").IsVisible);
        Assert.True(mailbox.IsFirstDownload);
        Assert.True(UiHarness.Find<Border>(window, "UnreadPill").IsVisible);
        UiHarness.Capture(window, $"first-download-first-page-{theme.ToString().ToLowerInvariant()}");

        // The card goes when the download ends, before the list is refreshed from the cache: the end of the whole
        // pass is waited for, not only the flag.
        gate.Release(10);
        UiHarness.WaitUntil(() => !mailbox.IsFirstDownload && !shell.SyncNowCommand.IsRunning && mailbox.Messages.Count == total, "first download finished");
        UiHarness.Pump();
        Assert.False(UiHarness.Find<Border>(window, "FirstDownloadCard").IsVisible);
        Assert.Equal(total, mailbox.Messages.Count);
        Assert.Equal(0, harness.Server.ServerCallsOnUiThread);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Folder_opened_for_the_first_time_downloads_at_once_with_a_loading_animation(AppTheme theme)
    {
        using var harness = new UiHarness(theme: theme);
        for (var i = 0; i < 30; i++)
        {
            harness.Server["Clients"].Add("Client", "client@example.org", $"Client {i}", "Body.", UiHarness.Now.AddDays(-1).AddMinutes(-i));
        }

        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.OpenAddAccountCommand.Execute(null);
        var dialog = Assert.IsType<AddAccountViewModel>(shell.Overlay);
        dialog.SignInWithProviderCommand.Execute(Shirmail.Domain.Accounts.OAuthProvider.Google);
        UiHarness.Pump();
        harness.OAuth.Pending.SetResult(new OAuthAuthorization(new OAuthTokens("access", DateTimeOffset.UtcNow.AddHours(1), "refresh"), "ada@gmail.com", "Ada Lovelace"));
        // IsSyncing goes false before the pass ends (the list and counters are refreshed after): a sync requested
        // meanwhile is not started, so the end of the command is waited for.
        UiHarness.WaitUntil(() => shell.Mailbox is { IsFirstDownload: false, Messages.Count: > 0 } && !shell.IsSyncing && !shell.SyncNowCommand.IsRunning, "inbox downloaded");
        var mailbox = shell.Mailbox!;

        // A pass is running and stuck on INBOX: opening a folder must not wait for it.
        var inboxHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clientsHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Server.HeldFolders["INBOX"] = inboxHeld;
        harness.Server.HeldFolders["Clients"] = clientsHeld;
        harness.Server["INBOX"].Add("New", "new@example.org", "Arrived", "Body.", UiHarness.Now);
        UiHarness.Run(() => { shell.RequestSync(); return Task.CompletedTask; });
        UiHarness.WaitUntil(() => shell.IsSyncing, "pass running");

        mailbox.SelectedFolder = mailbox.UserFolders.Single(f => f.Folder.Path == "Clients");
        UiHarness.WaitUntil(() => mailbox.ShowsFolderLoader, "loading animation shown");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "FolderLoader").IsVisible);
        Assert.Equal("Downloading messages…", UiHarness.Find<TextBlock>(window, "FolderLoaderText").Text);
        Assert.False(UiHarness.Find<TextBlock>(window, "EmptyFolderText").IsVisible);
        UiHarness.Capture(window, $"folder-first-open-loading-{theme.ToString().ToLowerInvariant()}");

        clientsHeld.SetResult();
        UiHarness.WaitUntil(() => mailbox.Messages.Count == 30 && !mailbox.IsFolderDownloading, "folder shown");
        Assert.True(shell.IsSyncing, "the folder appeared while the pass was still running");
        UiHarness.Pump();
        Assert.False(UiHarness.Find<StackPanel>(window, "FolderLoader").IsVisible);

        inboxHeld.SetResult();
        UiHarness.WaitUntil(() => !shell.IsSyncing, "pass finished");
        Assert.Equal(0, harness.Server.ServerCallsOnUiThread);
        window.Close();
    }
}

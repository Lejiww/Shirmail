// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>What each account keeps on this device, and the button that gives the room back.</summary>
public sealed class DeviceStorageUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void The_messages_kept_are_counted_then_freed_and_read_again_from_the_server(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);

        // Only the messages read are kept here: a download ahead running in the background would fill the copy again.
        harness.Session.Current = harness.Session.Current with { DownloadAhead = false };
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;

        // Messages read: their content is kept on this device.
        foreach (var message in mailbox.Messages.Take(2).ToList())
        {
            mailbox.SelectedMessage = message;
            UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && ReferenceEquals(mailbox.Reading.Message, message), "message loaded");
        }

        var read = mailbox.SelectedMessage!.Summary.Key;
        var kept = Assert.Single(UiHarness.Run(() => harness.MailStore.GetStoredContentAsync(CancellationToken.None)));
        Assert.True(kept.Messages >= 2 && kept.Bytes > 0);
        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Downloads));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.WaitUntil(() => settings.StorageItems.Count == 1, "storage measured");
        var item = settings.StorageItems[0];
        Assert.Equal("helene@example.org", item.Address);
        Assert.True(item.CanFree);
        Assert.Contains(harness.Localizer.Plural("settings.storage.kept", kept.Messages, ("size", string.Empty)).TrimEnd(), item.Kept, StringComparison.Ordinal);
        Assert.StartsWith(kept.Messages.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Kept, StringComparison.Ordinal);
        UiHarness.Pump();
        Assert.True(UiHarness.Find<StackPanel>(window, "StorageGroup").IsEffectivelyVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-storage-{theme.ToString().ToLowerInvariant()}-{language}");

        UiHarness.Run(() => settings.FreeStorageCommand.ExecuteAsync(item));
        Assert.False(Assert.Single(settings.StorageItems).CanFree);
        Assert.Equal(harness.Localizer["settings.storage.none"], settings.StorageItems[0].Kept);
        Assert.Equal(harness.Localizer.Plural("settings.storage.freed", kept.Messages, ("account", "helene@example.org")), UiHarness.Find<TextBlock>(window, "StorageStatus").Text);
        Assert.Null(UiHarness.Run(() => harness.MailStore.GetContentAsync(read, CancellationToken.None)));

        // Nothing was lost: the message is still listed, and opens again from the server.
        settings.CloseCommand.Execute(null);
        var again = mailbox.Messages.First(m => m.Summary.Key != read);
        mailbox.SelectedMessage = again;
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && ReferenceEquals(mailbox.Reading.Message, again), "another message loaded");
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Summary.Key == read);
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.Message?.Summary.Key == read, "freed message loaded again");
        Assert.NotNull(UiHarness.Run(() => harness.MailStore.GetContentAsync(read, CancellationToken.None)));
        window.Close();
    }
}

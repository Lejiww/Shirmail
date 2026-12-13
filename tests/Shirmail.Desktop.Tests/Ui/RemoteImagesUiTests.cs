// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using TheArtOfDev.HtmlRenderer.Avalonia;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Remote images load only with consent; tracking pixels are detected, announced and blocked.</summary>
public sealed class RemoteImagesUiTests
{
    private const string Tracker = "https://tech.example.org/track/open.gif?id=8841";

    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, ReadingViewModel Reading) OpenNewsletter(Func<UserPreferences, UserPreferences>? settings = null, AppTheme theme = AppTheme.Light)
    {
        var harness = new UiHarness(theme: theme);
        if (settings is not null)
        {
            harness.Session.Current = settings(harness.Session.Current);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Newsletter Tech");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && !mailbox.Reading.IsLoadingImages, "newsletter loaded");
        UiHarness.Pump();
        return (harness, shell, window, mailbox.Reading);
    }

    private static string Rendered(Window window) => UiHarness.Find<HtmlLabel>(window, "HtmlBody").Text ?? string.Empty;

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void By_default_nothing_is_fetched_and_the_tracking_pixel_is_announced(AppTheme theme)
    {
        var (harness, _, window, reading) = OpenNewsletter(theme: theme);
        using var _ = harness;

        Assert.Empty(harness.Images.Requested);
        Assert.Equal("2 remote images were blocked to protect your privacy.", UiHarness.Find<TextBlock>(window, "BlockedImagesNotice").Text);
        Assert.True(UiHarness.Find<Button>(window, "LoadImagesButton").IsVisible);
        Assert.True(UiHarness.Find<Border>(window, "TrackerNotice").IsVisible);
        Assert.Equal("1 tracking pixel was blocked.", UiHarness.Find<TextBlock>(window, "TrackerNoticeText").Text);
        Assert.True(UiHarness.Find<Button>(window, "LoadTrackersButton").IsVisible);

        var info = UiHarness.Find<Button>(window, "TrackerInfo");
        Assert.Equal("Details of the tracking pixels", Avalonia.Automation.AutomationProperties.GetName(info));
        Assert.StartsWith("A tracking pixel is a tiny", Avalonia.Automation.AutomationProperties.GetHelpText(info), StringComparison.Ordinal);
        Assert.NotNull(ToolTip.GetTip(info));
        Assert.NotNull(info.Flyout);

        var detail = Assert.Single(reading.TrackerDetails);
        Assert.Equal("tech.example.org", detail.Host);
        Assert.Equal(Tracker, detail.Address);
        Assert.Equal("Blocked: no request was sent.", detail.Status);
        Assert.Contains("Its address has the shape of an open-tracking endpoint.", detail.Reasons);
        Assert.False(detail.HasService);

        var html = Rendered(window);
        Assert.DoesNotContain("example.org/dossier", html, StringComparison.Ordinal);
        Assert.DoesNotContain("track/open", html, StringComparison.Ordinal);
        Assert.Contains("Illustration du dossier", html, StringComparison.Ordinal);
        Assert.Equal(3, reading.Content!.BlockedRemoteImages);
        UiHarness.Capture(window, $"reading-trackers-{theme.ToString().ToLowerInvariant()}");

        info.Flyout!.ShowAt(info);
        UiHarness.Pump();
        var panel = Assert.IsType<StackPanel>(((Avalonia.Controls.Flyout)info.Flyout).Content is ScrollViewer scroll ? scroll.Content : null);
        var list = panel.Children.OfType<ItemsControl>().Single();
        Assert.Equal(1, list.ItemCount);
        UiHarness.Capture(window, $"reading-trackers-details-{theme.ToString().ToLowerInvariant()}");
        info.Flyout.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public void Loading_images_of_one_message_keeps_its_tracking_pixel_blocked()
    {
        var (harness, shell, window, reading) = OpenNewsletter();
        using var _ = harness;

        UiHarness.Run(() => reading.LoadImagesCommand.ExecuteAsync(null));
        UiHarness.Pump();

        Assert.Equal(["https://cdn.tech.example.org/dossier.png", "https://cdn.tech.example.org/outil.png"], harness.Images.Requested.Select(u => u.AbsoluteUri).Order());
        Assert.Equal(2, Rendered(window).Split(TestImageFetcher.Png).Length - 1);
        Assert.False(UiHarness.Find<Button>(window, "LoadImagesButton").IsVisible);
        Assert.Equal("1 tracking pixel was blocked.", reading.TrackerNoticeText);

        // The next message starts blocked again: the choice was for that message only.
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => reading.IsLoaded, "next message");
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Newsletter Tech");
        UiHarness.WaitUntil(() => reading.IsLoaded && reading.HasHtml, "newsletter again");
        Assert.True(reading.HasBlockedImages);
        window.Close();
    }

    [AvaloniaFact]
    public void The_user_can_load_the_tracking_pixel_anyway_or_keep_it_blocked()
    {
        var (harness, _, window, reading) = OpenNewsletter();
        using var _ = harness;

        reading.KeepTrackersBlockedCommand.Execute(null);
        UiHarness.Pump();
        Assert.False(UiHarness.Find<Border>(window, "TrackerNotice").IsVisible);
        Assert.Empty(harness.Images.Requested);

        reading.TrackerNoticeDismissed = false;
        UiHarness.Run(() => reading.LoadTrackersCommand.ExecuteAsync(null));
        UiHarness.Pump();
        Assert.Equal([Tracker], harness.Images.Requested.Select(u => u.AbsoluteUri));
        Assert.Equal("Requested: its server was contacted.", Assert.Single(reading.TrackerDetails).Status);
        Assert.Equal("This message contains 1 tracking pixel. It was loaded: the sender may know you opened it.", UiHarness.Find<TextBlock>(window, "TrackerNoticeText").Text);
        Assert.False(UiHarness.Find<Button>(window, "LoadTrackersButton").IsVisible);
        Assert.True(reading.HasBlockedImages);
        window.Close();
    }

    [AvaloniaFact]
    public void Tracking_pixels_can_be_shown_in_the_message_without_any_request()
    {
        var (harness, _, window, reading) = OpenNewsletter();
        using var _ = harness;
        Assert.DoesNotContain("Tracking pixel 1", Rendered(window), StringComparison.Ordinal);

        var toggle = UiHarness.Find<Avalonia.Controls.Primitives.ToggleButton>(window, "HighlightTrackersButton");
        toggle.IsChecked = true;
        UiHarness.WaitUntil(() => Rendered(window).Contains("Tracking pixel 1", StringComparison.Ordinal), "tracker marked");
        Assert.True(reading.HighlightTrackers);
        Assert.Empty(harness.Images.Requested);
        Assert.DoesNotContain("track/open", Rendered(window), StringComparison.Ordinal);
        Assert.Equal("1. tech.example.org", Assert.Single(reading.TrackerDetails).Title);
        Assert.DoesNotContain("Tracking pixel", reading.Content!.Html!, StringComparison.Ordinal);
        UiHarness.Capture(window, "reading-trackers-highlighted");

        toggle.IsChecked = false;
        UiHarness.WaitUntil(() => !Rendered(window).Contains("Tracking pixel 1", StringComparison.Ordinal), "mark removed");
        window.Close();
    }

    [AvaloniaFact]
    public void Automatic_loading_still_blocks_tracking_pixels_unless_the_user_turns_blocking_off()
    {
        var (harness, _, window, reading) = OpenNewsletter(p => p with { LoadRemoteImages = true });
        using (harness)
        {
            Assert.Equal(2, harness.Images.Requested.Count);
            Assert.DoesNotContain(harness.Images.Requested, u => u.AbsoluteUri == Tracker);
            Assert.False(reading.HasBlockedImages);
            Assert.True(reading.TrackersBlocked);
            window.Close();
        }

        (harness, _, window, reading) = OpenNewsletter(p => p with { LoadRemoteImages = true, BlockTrackingPixels = false });
        using (harness)
        {
            Assert.Equal(3, harness.Images.Requested.Count);
            Assert.False(reading.TrackersBlocked);
            Assert.True(reading.ShowTrackerNotice);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Without_warning_the_tracking_pixel_is_blocked_silently()
    {
        var (harness, _, window, reading) = OpenNewsletter(p => p with { WarnTrackingPixels = false });
        using var _ = harness;

        Assert.Equal(1, reading.BlockedTrackingPixels);
        Assert.False(UiHarness.Find<Border>(window, "TrackerNotice").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Replies_quote_the_message_without_any_remote_image_even_after_loading()
    {
        var (harness, _, window, reading) = OpenNewsletter(p => p with { LoadRemoteImages = true, BlockTrackingPixels = false });
        using var _ = harness;

        Assert.Contains(TestImageFetcher.Png, Rendered(window), StringComparison.Ordinal);
        var quoted = reading.Content!.Html!;
        Assert.DoesNotContain("example.org/", quoted.Replace("https://tech.example.org/semaine", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("data:image", quoted, StringComparison.Ordinal);
        Assert.DoesNotContain("data-shirmail", quoted, StringComparison.Ordinal);
        Assert.Contains("Illustration du dossier", quoted, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Images_that_cannot_be_loaded_fall_back_to_their_text()
    {
        var (harness, _, window, reading) = OpenNewsletter();
        using var _ = harness;
        harness.Images.Broken = true;

        UiHarness.Run(() => reading.LoadImagesCommand.ExecuteAsync(null));
        UiHarness.Pump();

        Assert.Equal("2 images could not be loaded.", UiHarness.Find<TextBlock>(window, "FailedImagesNotice").Text);
        Assert.Contains("Capture de l'outil", Rendered(window), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Privacy_settings_default_to_blocking_and_keep_their_warning_visible(AppTheme theme)
    {
        var (harness, shell, window, _) = OpenNewsletter(theme: theme);
        using var _ = harness;
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = shell.OpenedSettings!;
        settings.Show(SettingsSection.Reading);
        UiHarness.Pump();

        Assert.False(settings.LoadRemoteImages);
        Assert.True(settings.BlockTrackingPixels);
        Assert.True(settings.WarnTrackingPixels);
        Assert.True(UiHarness.Find<Border>(window, "RemoteImagesWarning").IsVisible);
        UiHarness.Find<ToggleSwitch>(window, "WarnTrackersBox").BringIntoView();
        UiHarness.Pump();
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-privacy-{theme.ToString().ToLowerInvariant()}");

        settings.LoadRemoteImages = true;
        settings.BlockTrackingPixels = false;
        settings.WarnTrackingPixels = false;
        UiHarness.Run(() => settings.PendingSave);
        var saved = harness.Store.Saved!;
        Assert.True(saved.LoadRemoteImages);
        Assert.False(saved.BlockTrackingPixels);
        Assert.False(saved.WarnTrackingPixels);
        Assert.True(harness.Session.Current.LoadRemoteImages);
        window.Close();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Domain.Mail;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Images of a sender load by themselves only when the user chose it and the message proves its origin.</summary>
public sealed class TrustedImagesUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window) Start(string? dmarc, Func<UiHarness, UserPreferences>? settings = null)
    {
        var harness = new UiHarness();
        if (dmarc is not null)
        {
            const string from = "Newsletter Tech <news@tech.example.org>";
            var results = $"imap.example.org; dmarc={dmarc} header.from=tech.example.org";
            harness.Server.HeaderSections["Les nouveautés de la semaine"] =
            [
                new HeaderField("From", from, "From: " + from),
                new HeaderField("Authentication-Results", results, "Authentication-Results: " + results),
            ];
        }

        if (settings is not null)
        {
            harness.Session.Current = settings(harness);
        }

        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static ReadingViewModel OpenNewsletter(ShellViewModel shell)
    {
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Newsletter Tech");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && !mailbox.Reading.IsLoadingImages, "newsletter loaded");
        UiHarness.Settle(300);
        return mailbox.Reading;
    }

    private static void Answer(ShellViewModel shell, Task pending, bool confirm = true)
    {
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel || pending.IsCompleted, "confirmation");
        if (shell.Overlay is ConfirmViewModel dialog)
        {
            (confirm ? dialog.ConfirmCommand : dialog.CancelCommand).Execute(null);
        }

        UiHarness.Run(() => pending);
    }

    [AvaloniaFact]
    public void The_sender_is_trusted_only_by_the_users_choice_and_then_its_proven_messages_load_their_images()
    {
        var (harness, shell, window) = Start("pass");
        using var _ = harness;
        var reading = OpenNewsletter(shell);
        Assert.Equal("news@tech.example.org", reading.SenderAddress);
        Assert.Empty(harness.Images.Requested);
        Assert.True(UiHarness.Find<Button>(window, "TrustImagesButton").IsVisible);
        UiHarness.Capture(window, "reading-images-trust-offer");

        // Declined: nothing is kept, nothing is fetched.
        Answer(shell, reading.AlwaysLoadImagesCommand.ExecuteAsync(null), confirm: false);
        Assert.Empty(harness.Session.Current.ImageSenders);
        Assert.Empty(harness.Images.Requested);

        Answer(shell, reading.AlwaysLoadImagesCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => !reading.IsLoadingImages, "images loaded");
        Assert.Equal(["news@tech.example.org"], harness.Session.Current.ImageSenders);
        Assert.Equal(["news@tech.example.org"], UiHarness.Run(() => harness.Store.LoadAsync(CancellationToken.None)).ImageSenders);
        Assert.NotEmpty(harness.Images.Requested);
        Assert.False(UiHarness.Find<Button>(window, "TrustImagesButton").IsVisible);
        // The tracking pixel stays blocked: trusting the images is not accepting to be tracked.
        Assert.Equal(1, reading.BlockedTrackingPixels);

        // Opened again later: the images load without a click.
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.First(m => m.Sender != "Newsletter Tech");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "other message loaded");
        harness.Images.Requested.Clear();
        reading = OpenNewsletter(shell);
        UiHarness.WaitUntil(() => !harness.Images.Requested.IsEmpty && !reading.IsLoadingImages, "trusted images loaded");
        Assert.False(reading.HasBlockedImages);
        Assert.False(reading.HasImageTrustNotice);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("fail")]
    [InlineData(null)]
    public void A_message_that_does_not_prove_its_origin_cannot_make_its_sender_trusted(string? dmarc)
    {
        var (harness, shell, window) = Start(dmarc);
        using var _ = harness;
        var reading = OpenNewsletter(shell);

        Answer(shell, reading.AlwaysLoadImagesCommand.ExecuteAsync(null));
        Assert.Empty(harness.Session.Current.ImageSenders);
        Assert.Empty(harness.Images.Requested);
        Assert.Equal(harness.Localizer["reading.images.trust.refused"], reading.ImageTrustNotice);
        Assert.True(UiHarness.Find<StackPanel>(window, "ImageTrustNoticeRow").IsVisible);
        UiHarness.Capture(window, $"reading-images-trust-refused-{dmarc ?? "none"}");
        window.Close();
    }

    [AvaloniaFact]
    public void A_forged_message_of_a_trusted_sender_keeps_its_images_blocked_and_the_list_is_managed_in_the_settings()
    {
        var (harness, shell, window) = Start("fail", h => ImageTrust.With(h.Session.Current, "news@tech.example.org"));
        using var _ = harness;
        var reading = OpenNewsletter(shell);
        UiHarness.WaitUntil(() => reading.HasImageTrustNotice, "notice shown");

        Assert.Empty(harness.Images.Requested);
        Assert.True(reading.HasBlockedImages);
        Assert.Equal(harness.Localizer["reading.images.trust.unproven"], reading.ImageTrustNotice);
        // Loading them for this message stays possible, by hand.
        Assert.True(UiHarness.Find<Button>(window, "LoadImagesButton").IsVisible);

        UiHarness.Run(() => shell.OpenSettingsAsync(SettingsSection.Reading));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.Settle(250);
        var sender = Assert.Single(settings.ImageSenders);
        Assert.Equal("news@tech.example.org", sender.Address);
        Assert.True(UiHarness.Find<ItemsControl>(window, "ImageSendersList").IsVisible);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), "settings-image-senders");

        settings.RemoveImageSenderCommand.Execute(sender);
        UiHarness.Pump();
        Assert.Empty(harness.Session.Current.ImageSenders);
        Assert.True(UiHarness.Find<TextBlock>(window, "ImageSendersEmpty").IsVisible);
        window.Close();
    }
}

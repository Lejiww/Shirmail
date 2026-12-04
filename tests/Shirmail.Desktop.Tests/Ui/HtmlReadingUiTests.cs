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

/// <summary>HTML messages are rendered (sanitized, no script, nothing fetched) with a plain-text alternative.</summary>
public sealed class HtmlReadingUiTests
{
    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window, MailboxViewModel Mailbox) OpenNewsletter(AppTheme theme = AppTheme.Light)
    {
        var harness = new UiHarness(theme: theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Newsletter Tech");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "newsletter loaded");
        UiHarness.Pump();
        return (harness, shell, window, mailbox);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Html_message_is_rendered_with_a_privacy_notice(AppTheme theme)
    {
        var (harness, _, window, mailbox) = OpenNewsletter(theme);
        using var _ = harness;

        Assert.True(mailbox.Reading.ShowHtml);
        Assert.True(UiHarness.Find<Border>(window, "HtmlFrame").IsVisible);
        Assert.False(UiHarness.Find<SelectableTextBlock>(window, "ReadingBody").IsVisible);
        var rendered = UiHarness.Find<HtmlLabel>(window, "HtmlBody").Text;
        Assert.Contains("Tech Weekly", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("data-shirmail-remote", rendered, StringComparison.Ordinal);
        Assert.Equal("2 remote images were blocked to protect your privacy.", UiHarness.Find<TextBlock>(window, "BlockedImagesNotice").Text);
        Assert.True(UiHarness.Find<HtmlLabel>(window, "HtmlBody").Bounds.Height > 200);
        UiHarness.Capture(window, $"reading-html-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [AvaloniaFact]
    public void Html_message_can_be_shown_as_plain_text()
    {
        var (harness, _, window, mailbox) = OpenNewsletter();
        using var _ = harness;

        mailbox.Reading.ToggleFormatCommand.Execute(null);
        UiHarness.Pump();
        Assert.False(UiHarness.Find<Border>(window, "HtmlFrame").IsVisible);
        Assert.True(UiHarness.Find<SelectableTextBlock>(window, "ReadingBody").IsVisible);
        Assert.Equal("Show formatted", mailbox.Reading.FormatToggleText);

        // Another message resets the choice.
        mailbox.SelectedMessage = mailbox.Messages[0];
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "next message loaded");
        Assert.True(mailbox.Reading.PreferHtml);
        Assert.False(mailbox.Reading.HasHtml);
        window.Close();
    }

    [AvaloniaFact]
    public void Web_view_area_stays_shown_while_the_next_message_loads()
    {
        var (harness, _, window, mailbox) = OpenNewsletter();
        using var _ = harness;
        var reading = mailbox.Reading;
        Assert.True(reading.ShowHtmlArea);

        // Between two HTML messages the native view is never hidden (WebView2 could stay blank).
        reading.Html = null;
        reading.State = ReadingState.Loading;
        Assert.True(reading.ShowHtmlArea);

        // A plain-text message, or one shown as text: the text replaces the web view.
        reading.State = ReadingState.Loaded;
        Assert.False(reading.ShowHtmlArea);
        Assert.True(reading.ShowText);
        reading.State = ReadingState.Unavailable;
        Assert.False(reading.ShowHtmlArea);
        window.Close();
    }

    [AvaloniaFact]
    public void A_clicked_link_shows_its_real_address_before_opening()
    {
        var (harness, shell, window, mailbox) = OpenNewsletter();
        using var _ = harness;
        Uri? opened = null;
        mailbox.Reading.LinkApproved += (_, uri) => opened = uri;

        var pending = mailbox.Reading.OpenLinkCommand.ExecuteAsync("https://tech.example.org/semaine");
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "link confirmation");
        var confirm = (ConfirmViewModel)shell.Overlay!;
        Assert.Contains("https://tech.example.org/semaine", confirm.Message, StringComparison.Ordinal);
        confirm.ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
        Assert.Equal(new Uri("https://tech.example.org/semaine"), opened);

        opened = null;
        UiHarness.Run(() => mailbox.Reading.OpenLinkCommand.ExecuteAsync("javascript:alert(1)"));
        UiHarness.Run(() => mailbox.Reading.OpenLinkCommand.ExecuteAsync("file:///C:/Windows/system32/calc.exe"));
        Assert.Null(opened);
        Assert.False(shell.Overlay is ConfirmViewModel);
        window.Close();
    }

    [Theory]
    [InlineData("data:image/png;base64,AAAA", true)]
    [InlineData("data:image/svg+xml;base64,AAAA", false)]
    [InlineData("https://tracker.example/pixel.gif", false)]
    [InlineData("http://tracker.example/pixel.gif", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("cid:logo", false)]
    [InlineData(null, false)]
    public void The_renderer_may_only_load_the_message_own_images(string? source, bool allowed)
    {
        Assert.Equal(allowed, MessageContentView.IsAllowedImage(source));
    }
}

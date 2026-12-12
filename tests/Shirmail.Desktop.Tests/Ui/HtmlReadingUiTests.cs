// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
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
    public void An_address_written_in_a_text_message_is_a_link_that_asks_before_opening()
    {
        var harness = new UiHarness();
        using var _ = harness;
        const string body = "Bonjour,\nle plan est sur https://plans.example.org/chantier (version 2).\nPaul";
        harness.Server["INBOX"].Add("Paul Martin", "paul@example.org", "Plan du chantier", body, UiHarness.Now, seen: true);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Subject == "Plan du chantier");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();

        // The text is whole, and still selectable; the address is one underlined run of it.
        var block = UiHarness.Find<SelectableTextBlock>(window, "ReadingBody");
        Assert.True(block.IsVisible);
        Assert.Equal(mailbox.Reading.Body, block.Inlines!.Text);
        var link = Assert.Single(block.Inlines!.OfType<Avalonia.Controls.Documents.Run>(), run => run.TextDecorations is not null);
        Assert.Equal("https://plans.example.org/chantier", link.Text);

        // A click on it: the real address is shown first, nothing opens by itself.
        var launched = new List<Uri>();
        var view = block.FindAncestorOfType<MessageContentView>()!;
        view.LaunchOverride = uri =>
        {
            launched.Add(uri);
            return Task.CompletedTask;
        };
        var start = mailbox.Reading.Body.IndexOf("https://", StringComparison.Ordinal);
        var place = block.TextLayout.HitTestTextPosition(start + 3);
        var point = block.TranslatePoint(new Avalonia.Point(place.X + 1 + block.Padding.Left, place.Y + (place.Height / 2) + block.Padding.Top), window)!.Value;
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, Avalonia.Input.MouseButton.Left);
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "link confirmation");
        Assert.Empty(launched);
        var confirm = (ConfirmViewModel)shell.Overlay!;
        Assert.Contains("https://plans.example.org/chantier", confirm.Message, StringComparison.Ordinal);
        confirm.ConfirmCommand.Execute(null);
        UiHarness.WaitUntil(() => launched.Count == 1, "link opened");
        Assert.Equal(new Uri("https://plans.example.org/chantier"), launched[0]);

        // A click beside the address opens nothing.
        var beside = block.TranslatePoint(new Avalonia.Point(2 + block.Padding.Left, 4 + block.Padding.Top), window)!.Value;
        window.MouseDown(beside, Avalonia.Input.MouseButton.Left);
        window.MouseUp(beside, Avalonia.Input.MouseButton.Left);
        UiHarness.Pump();
        Assert.False(shell.Overlay is ConfirmViewModel);
        Assert.Single(launched);
        window.Close();
    }

    [AvaloniaFact]
    public void A_clicked_link_shows_its_real_address_before_opening()
    {
        var (harness, shell, window, mailbox) = OpenNewsletter();
        using var _ = harness;
        Uri? opened = null;

        var pending = mailbox.Reading.ApproveLinkAsync("https://tech.example.org/semaine");
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "link confirmation");
        var confirm = (ConfirmViewModel)shell.Overlay!;
        Assert.Contains("https://tech.example.org/semaine", confirm.Message, StringComparison.Ordinal);
        confirm.ConfirmCommand.Execute(null);
        UiHarness.Run(async () => opened = await pending);
        Assert.Equal(new Uri("https://tech.example.org/semaine"), opened);

        UiHarness.Run(async () => opened = await mailbox.Reading.ApproveLinkAsync("javascript:alert(1)"));
        Assert.Null(opened);
        UiHarness.Run(async () => opened = await mailbox.Reading.ApproveLinkAsync("file:///C:/Windows/system32/calc.exe"));
        Assert.Null(opened);
        Assert.False(shell.Overlay is ConfirmViewModel);
        window.Close();
    }

    [AvaloniaFact]
    public void A_confirmed_link_opens_once_although_several_views_show_the_message()
    {
        var (harness, shell, window, _) = OpenNewsletter();
        using var _ = harness;
        var views = window.GetVisualDescendants().OfType<MessageContentView>().ToList();
        Assert.True(views.Count > 1, "the message is shown by several views");
        var launched = new List<Uri>();
        foreach (var view in views)
        {
            view.LaunchOverride = uri =>
            {
                launched.Add(uri);
                return Task.CompletedTask;
            };
        }

        var pending = views[0].OpenLinkAsync("https://tech.example.org/semaine");
        UiHarness.WaitUntil(() => shell.Overlay is ConfirmViewModel, "link confirmation");
        ((ConfirmViewModel)shell.Overlay!).ConfirmCommand.Execute(null);
        UiHarness.Run(() => pending);
        Assert.Equal([new Uri("https://tech.example.org/semaine")], launched);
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

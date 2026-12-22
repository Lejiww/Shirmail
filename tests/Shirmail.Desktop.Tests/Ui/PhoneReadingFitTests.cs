// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Shirmail.Domain.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Reading on a narrow phone: a long subject, the details of a message. Like the other phone tests, these run only
/// when asked for: SHIRMAIL_PHONE_SHOWCASE=1.
/// </summary>
public sealed class PhoneReadingFitTests
{
    private const int PhoneWidth = 328;
    private const int PhoneHeight = 730;

    private const string LongSubject =
        "[Preview] Report Domain: example.org Submitter: enterprise.protection.example.com Report-ID: 7b7f2146e2044798914b64d18b03d4e8";

    public static bool Requested => PhoneShowcaseScreenshotTests.Requested;

    private static (UiHarness Harness, ShellViewModel Shell, Window Window) Open()
    {
        var harness = new UiHarness("en", AppTheme.Dark, server: ShowcaseScreenshotTests.Mailbox(UiHarness.Now));
        harness.Localizer.DeviceVariant = "phone";
        harness.Localizer.HidesKeyboardShortcuts = true;
        DeviceTraits.IsPhone = true;
        harness.Server["INBOX"].Add("DMARC Aggregate Report", "dmarcreport@example.com", LongSubject, "A report.", UiHarness.Now.AddMinutes(1));
        harness.Server.HeaderSections[LongSubject] =
        [
            new HeaderField("Authentication-Results", "mx.example.org; spf=pass smtp.mailfrom=example.com; dkim=pass header.d=example.com; dmarc=pass header.from=example.com",
                "Authentication-Results: mx.example.org; spf=pass smtp.mailfrom=example.com; dkim=pass header.d=example.com; dmarc=pass header.from=example.com"),
            new HeaderField("Received", "from out.example.com (out.example.com [203.0.113.9]) by mx.example.org with ESMTPS id 77; Thu, 17 Dec 2026 06:55:45 +0000",
                "Received: from out.example.com (out.example.com [203.0.113.9]) by mx.example.org with ESMTPS id 77; Thu, 17 Dec 2026 06:55:45 +0000"),
            new HeaderField("Received", "from localhost (localhost [127.0.0.1]) by out.example.com with SMTP id 12; Thu, 17 Dec 2026 06:55:43 +0000",
                "Received: from localhost (localhost [127.0.0.1]) by out.example.com with SMTP id 12; Thu, 17 Dec 2026 06:55:43 +0000"),
            new HeaderField("Message-ID", "<CANTRfh+irK07s4ssLNRNxf1VtBb6toAZvTgdyQcUyE_8w19ODA@mail.example.com>",
                "Message-ID: <CANTRfh+irK07s4ssLNRNxf1VtBb6toAZvTgdyQcUyE_8w19ODA@mail.example.com>"),
            new HeaderField("Subject", LongSubject, "Subject: " + LongSubject),
        ];
        UiHarness.Run(() => harness.AddAccountAsync(ShowcaseScreenshotTests.Persona, ShowcaseScreenshotTests.PersonaAddress));
        var shell = harness.CreateShell();
        var window = new Window { Content = new PhoneShellView { DataContext = shell }, Width = PhoneWidth, Height = PhoneHeight };
        window.Show();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Subject == LongSubject);
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Settle(200);
        return (harness, shell, window);
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void A_long_subject_leaves_the_room_to_the_message_until_it_is_touched()
    {
        var (harness, _, window) = Open();
        using var _ = harness;
        var subject = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "ReadingSubject" && t.IsEffectivelyVisible);
        UiHarness.Capture(window, "phone-long-subject");
        Assert.True(subject.TextLayout.TextLines.Count <= 3, $"{subject.TextLayout.TextLines.Count} lines");
        Assert.True(subject.Bounds.Height < PhoneHeight / 6.0, $"the subject takes {subject.Bounds.Height:0} of {PhoneHeight}");

        // Touched, it shows whole; another message shows its own on three lines at most again.
        subject.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, null!));
        UiHarness.Settle(100);
        Assert.True(subject.TextLayout.TextLines.Count > 3);
        UiHarness.Capture(window, "phone-long-subject-whole");
        window.Close();
    }

    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("it")]
    [InlineData("nl")]
    [InlineData("pl")]
    [InlineData("pt-BR")]
    public void What_privacy_kept_out_and_its_details_fit_the_screen_and_nothing_overlaps(string language)
    {
        using var harness = new UiHarness(language, AppTheme.Light);
        harness.Localizer.DeviceVariant = "phone";
        harness.Localizer.HidesKeyboardShortcuts = true;
        DeviceTraits.IsPhone = true;
        const string Sender = "news@tech.example.org";
        const string Proof = "mx.example.org; dmarc=pass header.from=tech.example.org";
        harness.Server.HeaderSections["Les nouveautés de la semaine"] =
        [
            new HeaderField("From", Sender, "From: " + Sender),
            new HeaderField("Authentication-Results", Proof, "Authentication-Results: " + Proof),
        ];
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = new Window { Content = new PhoneShellView { DataContext = shell }, Width = PhoneWidth, Height = PhoneHeight };
        window.Show();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        var mailbox = shell.Mailbox!;
        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Newsletter Tech");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded && mailbox.Reading.CanTrustImages, "newsletter loaded");
        UiHarness.Settle(200);

        var row = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PrivacyRow" && b.IsEffectivelyVisible);
        row.Flyout!.ShowAt(row);
        UiHarness.Settle(200);
        var notices = (Control)((Flyout)row.Flyout).Content!;
        var problems = Unfit(notices, $"phone-privacy-{language}");
        var trust = notices.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TrustImagesButton");
        Assert.True(trust.IsEffectivelyVisible);

        var info = notices.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TrackerInfo");
        info.Flyout!.ShowAt(info);
        UiHarness.Settle(200);
        var details = (ScrollViewer)((Flyout)info.Flyout).Content!;
        problems.AddRange(Unfit(details, $"phone-privacy-details-{language}"));
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

        // The details start under the title bar and use the width of the screen.
        Assert.True(details.Bounds.Width > PhoneWidth - 40, $"the details have {details.Bounds.Width:0} of {PhoneWidth}");
        var top = details.TranslatePoint(default, TopLevel.GetTopLevel(details)!)!.Value.Y;
        Assert.True(top < 100, $"the details start at {top:0}");
        info.Flyout.Hide();

        // Trusting the sender asks first: the page gives way to the question.
        trust.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiHarness.Settle(100);
        Assert.False(row.Flyout.IsOpen);
        window.Close();
    }

    /// <summary>What does not fit in the page showing <paramref name="content"/>, with a capture of that page.</summary>
    private static List<string> Unfit(Control content, string name)
    {
        var host = TopLevel.GetTopLevel(content)!;
        if (host is Window window)
        {
            UiHarness.Capture(window, name);
        }
        else
        {
#pragma warning disable CS0618 // PNG is the default encoder; the options overload adds nothing here.
            host.CaptureRenderedFrame()?.Save(Path.Combine(UiHarness.ScreenshotDirectory, name + ".png"));
#pragma warning restore CS0618
        }

        return [.. PhoneScreenFit.Problems(host, content, "tech.example.org").Concat(PhoneScreenFit.Overlaps(host, content)).Select(p => $"{name}: {p}")];
    }

    [AvaloniaFact(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    public void The_details_of_a_message_fit_the_screen_and_nothing_overlaps()
    {
        var (harness, shell, window) = Open();
        using var _ = harness;
        UiHarness.Run(() => shell.ShowMessageDetailsCommand.ExecuteAsync(null));
        var page = Assert.IsType<MessageDetailsViewModel>(shell.Overlay);
        Assert.True(page.IsLoaded);
        var problems = new List<string>();
        foreach (var tab in Enum.GetValues<MessageDetailsTab>())
        {
            page.ShowTabCommand.Execute(tab);
            if (tab == MessageDetailsTab.Route)
            {
                foreach (var hop in window.GetVisualDescendants().OfType<Expander>())
                {
                    hop.IsExpanded = false;
                }
            }

            UiHarness.Settle(200);
            UiHarness.Capture(window, $"phone-details-{tab.ToString().ToLowerInvariant()}");
            var host = window.GetVisualDescendants().OfType<Control>().First(c => c.Name == "OverlayHost");
            problems.AddRange(PhoneScreenFit.Problems(window, host, LongSubject).Select(p => $"{tab}: {p}"));
            problems.AddRange(PhoneScreenFit.Overlaps(window, host).Select(p => $"{tab}: {p}"));
        }

        // The title of the page on one line, the report's button under it.
        var title = UiHarness.Find<TextBlock>(window, "MessageDetailsTitle");
        Assert.Single(title.TextLayout.TextLines);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        window.Close();
    }
}

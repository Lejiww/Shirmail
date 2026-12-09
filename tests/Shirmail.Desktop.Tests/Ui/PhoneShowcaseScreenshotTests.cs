// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Screenshots of the phone app for the presentation page, with the same fictitious mailbox as
/// <see cref="ShowcaseScreenshotTests"/>. The phone shell changes the whole process (class handlers, full-screen
/// dialogs), so these run only when asked for, on their own: SHIRMAIL_PHONE_SHOWCASE=1.
/// </summary>
public sealed class PhoneShowcaseScreenshotTests
{
    private const int PhoneWidth = 412;
    private const int PhoneHeight = 892;

    public static bool Requested => Environment.GetEnvironmentVariable("SHIRMAIL_PHONE_SHOWCASE") == "1";

    private static (UiHarness Harness, ShellViewModel Shell, Window Window) Open(AppTheme theme)
    {
        var harness = new UiHarness("en", theme, server: ShowcaseScreenshotTests.Mailbox(UiHarness.Now));
        harness.Localizer.DeviceVariant = "phone";
        harness.Localizer.HidesKeyboardShortcuts = true;
        DeviceTraits.IsPhone = true;
        UiHarness.Run(() => harness.AddAccountAsync(ShowcaseScreenshotTests.Persona, ShowcaseScreenshotTests.PersonaAddress));
        var shell = harness.CreateShell();
        var window = new Window { Content = new PhoneShellView { DataContext = shell }, Width = PhoneWidth, Height = PhoneHeight };
        window.Show();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Phone_inbox_and_message(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        var mailbox = shell.Mailbox!;
        var suffix = theme.ToString().ToLowerInvariant();
        UiHarness.Capture(window, $"showcase-phone-inbox-{suffix}");

        mailbox.SelectedMessage = mailbox.Messages.Single(m => m.Sender == "Emma Laurent");
        UiHarness.WaitUntil(() => mailbox.Reading.IsLoaded, "message loaded");
        UiHarness.Pump();
        UiHarness.Capture(window, $"showcase-phone-message-{suffix}");
        window.Close();
    }

    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = "Phone screenshots: set SHIRMAIL_PHONE_SHOWCASE=1")]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Phone_calendar_week(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme);
        using var _ = harness;
        UiHarness.Run(() => shell.ShowCalendarCommand.ExecuteAsync(null));
        var page = shell.CalendarPage!;
        // The week to come: nothing in it is greyed as past.
        ShowcaseScreenshotTests.AddWeekEvents(harness, page, weeksAhead: 1);
        page.Mode = CalendarPeriod.Week;
        page.Anchor = page.Today.AddDays(7);
        UiHarness.Run(() => page.LoadAsync(CancellationToken.None));
        UiHarness.Pump();
        Assert.True(page.ShowsWeekList);
        UiHarness.Capture(window, $"showcase-phone-calendar-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }
}

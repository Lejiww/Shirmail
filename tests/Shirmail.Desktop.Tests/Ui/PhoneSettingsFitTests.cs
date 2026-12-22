// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Mobile.Views;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// Every page of the settings on a narrow phone, in each language shipped: nothing runs out of the screen and no
/// text is cut. Like the other phone tests, these run only when asked for: SHIRMAIL_PHONE_SHOWCASE=1.
/// </summary>
public sealed class PhoneSettingsFitTests
{
    /// <summary>A narrow phone (the width of a compact Android phone at its default display size).</summary>
    private const int PhoneWidth = 328;
    private const int PhoneHeight = 730;

    public static bool Requested => PhoneShowcaseScreenshotTests.Requested;

    private const string LongName = "Camille Bertrand-Lefèvre";

    private static (UiHarness Harness, ShellViewModel Shell, Window Window) Open(string language, double textScale = 1)
    {
        var harness = new UiHarness(language, AppTheme.Light, server: ShowcaseScreenshotTests.Mailbox(UiHarness.Now));
        harness.Localizer.DeviceVariant = "phone";
        harness.Localizer.HidesKeyboardShortcuts = true;
        DeviceTraits.IsPhone = true;
        UiHarness.Run(() => harness.AddAccountAsync(ShowcaseScreenshotTests.Persona, ShowcaseScreenshotTests.PersonaAddress));
        UiHarness.Run(() => harness.AddAccountAsync(LongName, "camille.bertrand-lefevre@mail.example.org"));
        // As they are on a new phone: one of each state.
        harness.Permissions = new TestPermissions { [DevicePermission.Contacts] = DevicePermissionState.Granted, [DevicePermission.Background] = DevicePermissionState.Granted, [DevicePermission.ExactAlarms] = DevicePermissionState.Included };
        var shell = harness.CreateShell();
        harness.Appearance.Apply(new UserPreferences { TextScale = textScale });
        var window = new Window { Content = new PhoneShellView { DataContext = shell }, Width = PhoneWidth, Height = PhoneHeight };
        window.Show();
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        return (harness, shell, window);
    }

    private static void Check(Window window, string name, List<string> problems)
    {
        window.Height = PhoneHeight;
        UiHarness.Settle(150);
        PhoneScreenFit.ShowWhole(window);
        UiHarness.Capture(window, name);
        // The page shown, not the list of messages it covers.
        var page = window.GetVisualDescendants().OfType<Control>().First(c => c.Name == "OverlayHost");
        problems.AddRange(PhoneScreenFit.Problems(window, page, LongName).Select(p => $"{name}: {p}"));
    }

    private static void Report(UiHarness harness, string language, string group, List<string> problems)
    {
        // The size of the text belongs to the whole application: back to the default for the tests that follow.
        harness.Appearance.Apply(new UserPreferences());
        var file = Path.Combine(UiHarness.ScreenshotDirectory, $"phone-fit-{language}-{group}.txt");
        File.WriteAllLines(file, problems);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    [InlineData("en", 1.0)]
    [InlineData("fr", 1.0)]
    [InlineData("fr", 1.3)]
    [InlineData("de", 1.0)]
    [InlineData("de", 1.3)]
    [InlineData("es", 1.0)]
    [InlineData("it", 1.0)]
    [InlineData("pt-BR", 1.0)]
    [InlineData("nl", 1.0)]
    [InlineData("pl", 1.0)]
    [InlineData("pl", 1.3)]
    public void Phone_settings_sections_fit_the_screen(string language, double textScale)
    {
        var (harness, shell, window) = Open(language, textScale);
        using var _ = harness;
        var problems = new List<string>();
        var name = textScale > 1 ? $"{language}-large" : language;

        UiHarness.Run(() => shell.OpenSettingsAsync(null));
        Check(window, $"phone-fit-{name}-settings-list", problems);
        shell.CloseOverlayCommand.Execute(null);

        // Assistants are reached on a computer only: a phone has no such section.
        foreach (var section in Enum.GetValues<SettingsSection>().Where(s => s != SettingsSection.Assistants))
        {
            UiHarness.Run(() => shell.OpenSettingsAsync(section));
            var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
            if (!settings.Sections.Any(s => s.Section == section))
            {
                // Not offered on this device (keyboard shortcuts on a phone without a keyboard map).
                shell.CloseOverlayCommand.Execute(null);
                continue;
            }

            if (section == SettingsSection.Downloads)
            {
                UiHarness.WaitUntil(() => settings.StorageItems.Count > 0, "storage measured");
            }

            Check(window, $"phone-fit-{name}-settings-{section.ToString().ToLowerInvariant()}", problems);
            if (section == SettingsSection.Permissions)
            {
                harness.Permissions!.Opens = false;
                settings.PermissionItems[0].IsOn = false;
                settings.PermissionItems[^1].IsOn = true;
                Check(window, $"phone-fit-{name}-settings-permissions-kept", problems);
            }

            if (section == SettingsSection.Notifications)
            {
                settings.SelectedNotificationScope = settings.NotificationScopes[^1];
                Check(window, $"phone-fit-{name}-settings-notifications-shared", problems);
                settings.SharesNotifications = false;
                Check(window, $"phone-fit-{name}-settings-notifications-own", problems);
                settings.SelectedNotificationScope = settings.NotificationScopes[0];
                Check(window, $"phone-fit-{name}-settings-notifications-apart", problems);
                UiHarness.Run(() => settings.PendingNotificationSave);
            }

            shell.CloseOverlayCommand.Execute(null);
            UiHarness.Pump();
        }

        window.Close();
        Report(harness, name, "settings", problems);
    }

    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    [InlineData("en", 1.0)]
    [InlineData("fr", 1.0)]
    [InlineData("fr", 1.3)]
    [InlineData("de", 1.0)]
    [InlineData("de", 1.3)]
    [InlineData("es", 1.0)]
    [InlineData("it", 1.0)]
    [InlineData("pt-BR", 1.0)]
    [InlineData("nl", 1.0)]
    [InlineData("pl", 1.0)]
    [InlineData("pl", 1.3)]
    public void Phone_account_settings_fit_the_screen(string language, double textScale)
    {
        var (harness, shell, window) = Open(language, textScale);
        using var _ = harness;
        var problems = new List<string>();
        var name = textScale > 1 ? $"{language}-large" : language;

        shell.OpenAccountsCommand.Execute(null);
        UiHarness.WaitUntil(() => shell.Overlay is not null, "accounts page");
        Check(window, $"phone-fit-{name}-accounts", problems);
        shell.CloseOverlayCommand.Execute(null);

        var account = shell.Accounts[^1].Account.Id;
        foreach (var section in Enum.GetValues<AccountSettingsSection>())
        {
            UiHarness.Run(() => shell.OpenAccountSettingsAsync(account, section));
            var view = UiHarness.Find<ListBox>(window, "AccountSettingsTabs");
            if (section == AccountSettingsSection.General)
            {
                Check(window, $"phone-fit-{name}-account-list", problems);
            }

            // The section as its page, as a tap on its line shows it.
            view.IsVisible = false;
            UiHarness.Find<ScrollViewer>(window, "AccountSettingsPages").IsVisible = true;
            Check(window, $"phone-fit-{name}-account-{section.ToString().ToLowerInvariant()}", problems);
            shell.CloseOverlayCommand.Execute(null);
            UiHarness.Pump();
        }

        window.Close();
        Report(harness, name, "account", problems);
    }

    [AvaloniaTheory(SkipUnless = nameof(Requested), Skip = "Phone screens: set SHIRMAIL_PHONE_SHOWCASE=1")]
    [InlineData("en")]
    [InlineData("fr")]
    public void Phone_pages_opened_from_the_settings_fit_the_screen(string language)
    {
        var (harness, shell, window) = Open(language);
        using var _ = harness;
        var problems = new List<string>();

        void Page(string name, Action open)
        {
            open();
            UiHarness.WaitUntil(() => shell.Overlay is not null, name);
            UiHarness.Settle(300);
            Check(window, $"phone-fit-{language}-{name}", problems);
            shell.CloseOverlayCommand.Execute(null);
            UiHarness.Pump();
        }

        Page("templates", () => shell.OpenTemplatesCommand.Execute(null));
        Page("rules", () => UiHarness.Run(() => shell.OpenRulesAsync(null)));
        Page("senders", () => shell.OpenSendersCommand.Execute(null));
        Page("cleanup", () => shell.OpenCleanupCommand.Execute(null));

        window.Close();
        Report(harness, language, "pages", problems);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>A translator drops a file in the languages folder, reloads, and sees the new language at once.</summary>
public sealed class TranslationsUiTests
{
    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "fr")]
    public void A_language_dropped_in_the_folder_appears_after_a_reload_with_its_share_translated(AppTheme theme, string language)
    {
        using var harness = new UiHarness(language, theme);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.OpenSettingsCommand.ExecuteAsync(null));
        var settings = Assert.IsType<SettingsViewModel>(shell.OpenedSettings);
        UiHarness.Pump();

        Assert.True(UiHarness.Find<StackPanel>(window, "TranslationsRow").IsVisible);
        Assert.All(settings.Languages, l => Assert.Equal(100, l.Completion));
        Assert.DoesNotContain(settings.Languages, l => l.Code == "sv");

        // The folder is made when asked for, and shown.
        string? opened = null;
        settings.OpenFolderRequested += (_, folder) => opened = folder;
        Assert.False(Directory.Exists(harness.UserLanguages));
        settings.OpenLanguagesFolderCommand.Execute(null);
        Assert.Equal(harness.UserLanguages, opened);
        Assert.True(Directory.Exists(harness.UserLanguages));

        // A translator starts Swedish, which Shirmail does not ship: two texts only.
        File.WriteAllText(Path.Combine(harness.UserLanguages, "sv.json"), """
            {
              "$meta": { "code": "sv", "name": "Swedish", "nativeName": "Svenska", "formatVersion": 1, "status": "draft" },
              "settings.title": "Inställningar",
              "settings.translations.reload": "Läs in språk igen"
            }
            """);
        settings.ReloadLanguagesCommand.Execute(null);
        UiHarness.Pump();

        var swedish = Assert.Single(settings.Languages, l => l.Code == "sv");
        Assert.InRange(swedish.Completion, 0, 1);
        Assert.True(swedish.IsIncomplete);
        Assert.Equal(language, settings.SelectedLanguage!.Code);

        settings.SelectedLanguage = swedish;
        UiHarness.Pump();
        Assert.Equal("sv", harness.Session.Current.Language);
        Assert.Equal("Läs in språk igen", harness.Localizer["settings.translations.reload"]);
        Assert.Equal("Läs in språk igen", UiHarness.Find<Button>(window, "ReloadLanguages").Content);
        // What Swedish does not translate yet is in English.
        Assert.Equal(TestLanguages.CreateLocalizer("en")["settings.translations.folder"], UiHarness.Find<Button>(window, "OpenLanguagesFolder").Content);
        Assert.Equal("sv", settings.SelectedLanguage!.Code);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-translations-{theme.ToString().ToLowerInvariant()}-{language}");

        // A corrected text shows after the next reload, without a restart.
        File.WriteAllText(Path.Combine(harness.UserLanguages, "sv.json"), """
            {
              "$meta": { "code": "sv", "name": "Swedish", "nativeName": "Svenska", "formatVersion": 1, "status": "draft" },
              "settings.translations.reload": "Läs in igen"
            }
            """);
        settings.ReloadLanguagesCommand.Execute(null);
        UiHarness.Pump();
        Assert.Equal("Läs in igen", UiHarness.Find<Button>(window, "ReloadLanguages").Content);

        // The file removed: back to English, which always exists.
        File.Delete(Path.Combine(harness.UserLanguages, "sv.json"));
        settings.ReloadLanguagesCommand.Execute(null);
        UiHarness.Pump();
        Assert.Equal("en", harness.Localizer.CurrentLanguage);
        Assert.Equal("en", settings.SelectedLanguage!.Code);
        Assert.DoesNotContain(settings.Languages, l => l.Code == "sv");
        window.Close();
    }

    public static readonly TheoryData<string> Shipped = ["en", "fr", "de", "es", "it", "pt-BR", "nl", "pl"];

    [Fact]
    public void The_eight_shipped_languages_are_offered_complete()
    {
        var localizer = TestLanguages.CreateLocalizer("en");
        foreach (var code in Shipped)
        {
            Assert.Contains(localizer.AvailableLanguages, l => l.Code == code);
            Assert.Equal(100, localizer.Completion(code));
        }
    }

    // Polish has three forms (1; 2-4 and 22-24 but not 12-14; the rest), Brazilian Portuguese counts 0 as one.
    [Theory]
    [InlineData("pl", 0, "Co 0 minut")]
    [InlineData("pl", 1, "Co 1 minutę")]
    [InlineData("pl", 2, "Co 2 minuty")]
    [InlineData("pl", 5, "Co 5 minut")]
    [InlineData("pl", 12, "Co 12 minut")]
    [InlineData("pl", 21, "Co 21 minut")]
    [InlineData("pl", 22, "Co 22 minuty")]
    [InlineData("pl", 25, "Co 25 minut")]
    [InlineData("pt-BR", 0, "A cada 0 minuto")]
    [InlineData("pt-BR", 1, "A cada 1 minuto")]
    [InlineData("pt-BR", 2, "A cada 2 minutos")]
    [InlineData("pt-BR", 21, "A cada 21 minutos")]
    [InlineData("de", 1, "Jede Minute")]
    [InlineData("de", 5, "Alle 5 Minuten")]
    [InlineData("en", 0, "Every 0 minutes")]
    [InlineData("en", 1, "Every minute")]
    public void Counts_take_the_form_of_their_language(string language, int count, string expected) =>
        Assert.Equal(expected, TestLanguages.CreateLocalizer(language).Plural("settings.mailCheck.every", count));

    [AvaloniaTheory]
    [InlineData("de", AppTheme.Light)]
    [InlineData("pl", AppTheme.Dark)]
    [InlineData("pt-BR", AppTheme.Light)]
    public void A_shipped_language_shows_in_the_window_with_its_counts(string language, AppTheme theme)
    {
        using var harness = new UiHarness(language, theme);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Pump();
        var unread = shell.Mailbox!.SelectedFolder!.Folder.UnreadCount;
        Assert.Equal(harness.Localizer.Plural("list.unread", unread), shell.Mailbox.UnreadText);
        Assert.NotEqual(TestLanguages.CreateLocalizer("en")["action.archive"], harness.Localizer["action.archive"]);
        UiHarness.Capture(window, $"mailbox-{language}-{theme.ToString().ToLowerInvariant()}");
        window.Close();
    }

    [Fact]
    public void A_file_in_the_users_folder_corrects_a_shipped_language_text_by_text()
    {
        var folder = Path.Combine(Path.GetTempPath(), "shirmail-tr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "fr.json"), """
                { "$meta": { "code": "fr", "name": "French", "nativeName": "Français" }, "action.cancel": "Laisser tomber" }
                """);
            var catalog = new Shirmail.Desktop.Localization.LanguageCatalog([TestLanguages.ShippedDirectory, folder], Microsoft.Extensions.Logging.Abstractions.NullLogger<Shirmail.Desktop.Localization.LanguageCatalog>.Instance);
            var localizer = new Shirmail.Desktop.Localization.Localizer(catalog.Discover(), "fr");

            Assert.Equal("Laisser tomber", localizer["action.cancel"]);
            Assert.Equal(TestLanguages.CreateLocalizer("fr")["action.archive"], localizer["action.archive"]);
            Assert.Equal(100, localizer.Completion("fr"));
            Assert.Equal(100, localizer.Completion("en"));
            Assert.Equal(0, localizer.Completion("xx"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

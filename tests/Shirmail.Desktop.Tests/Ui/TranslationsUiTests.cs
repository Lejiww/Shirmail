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
        Assert.DoesNotContain(settings.Languages, l => l.Code == "de");

        // The folder is made when asked for, and shown.
        string? opened = null;
        settings.OpenFolderRequested += (_, folder) => opened = folder;
        Assert.False(Directory.Exists(harness.UserLanguages));
        settings.OpenLanguagesFolderCommand.Execute(null);
        Assert.Equal(harness.UserLanguages, opened);
        Assert.True(Directory.Exists(harness.UserLanguages));

        // A translator starts German: two texts only.
        File.WriteAllText(Path.Combine(harness.UserLanguages, "de.json"), """
            {
              "$meta": { "code": "de", "name": "German", "nativeName": "Deutsch", "formatVersion": 1, "status": "draft" },
              "settings.title": "Einstellungen",
              "settings.translations.reload": "Sprachen neu laden"
            }
            """);
        settings.ReloadLanguagesCommand.Execute(null);
        UiHarness.Pump();

        var german = Assert.Single(settings.Languages, l => l.Code == "de");
        Assert.InRange(german.Completion, 0, 1);
        Assert.True(german.IsIncomplete);
        Assert.Equal(language, settings.SelectedLanguage!.Code);

        settings.SelectedLanguage = german;
        UiHarness.Pump();
        Assert.Equal("de", harness.Session.Current.Language);
        Assert.Equal("Sprachen neu laden", harness.Localizer["settings.translations.reload"]);
        Assert.Equal("Sprachen neu laden", UiHarness.Find<Button>(window, "ReloadLanguages").Content);
        // What German does not translate yet is in English.
        Assert.Equal(TestLanguages.CreateLocalizer("en")["settings.translations.folder"], UiHarness.Find<Button>(window, "OpenLanguagesFolder").Content);
        Assert.Equal("de", settings.SelectedLanguage!.Code);
        UiHarness.Capture(UiHarness.SettingsWindowOr(window), $"settings-translations-{theme.ToString().ToLowerInvariant()}-{language}");

        // A corrected text shows after the next reload, without a restart.
        File.WriteAllText(Path.Combine(harness.UserLanguages, "de.json"), """
            {
              "$meta": { "code": "de", "name": "German", "nativeName": "Deutsch", "formatVersion": 1, "status": "draft" },
              "settings.translations.reload": "Neu laden"
            }
            """);
        settings.ReloadLanguagesCommand.Execute(null);
        UiHarness.Pump();
        Assert.Equal("Neu laden", UiHarness.Find<Button>(window, "ReloadLanguages").Content);

        // The file removed: back to English, which always exists.
        File.Delete(Path.Combine(harness.UserLanguages, "de.json"));
        settings.ReloadLanguagesCommand.Execute(null);
        UiHarness.Pump();
        Assert.Equal("en", harness.Localizer.CurrentLanguage);
        Assert.Equal("en", settings.SelectedLanguage!.Code);
        Assert.DoesNotContain(settings.Languages, l => l.Code == "de");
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

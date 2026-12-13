// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A language of the list, with how much of it is translated.</summary>
public sealed record LanguageChoice(LanguageInfo Info, int Completion, string CompletionText)
{
    public string Code => Info.Code;

    public string NativeName => Info.NativeName;

    public bool IsIncomplete => Completion < 100;

    public override string ToString() => NativeName;
}

/// <summary>
/// Translations: the languages found in the files with their share translated, the user's languages folder (where a
/// new or corrected translation goes), and reading the files again so that a translation shows without a restart.
/// </summary>
public sealed partial class SettingsViewModel
{
    /// <summary>The guide for translators.</summary>
    public static readonly Uri TranslatingGuide = new("https://github.com/Lejiww/Shirmail/blob/main/TRANSLATING.md");

    /// <summary>Where the languages are found; none: no folder to open, nothing to reload.</summary>
    public LanguageCatalog? LanguageCatalog { get; init; }

    public bool CanManageLanguages => LanguageCatalog?.UserDirectory is not null;

    /// <summary>Raised with the folder to show in the file manager.</summary>
    public event EventHandler<string>? OpenFolderRequested;

    private IReadOnlyList<LanguageChoice> LanguageChoices() =>
        [.. _localizer.AvailableLanguages.Select(l =>
        {
            var completion = _localizer.Completion(l.Code);
            return new LanguageChoice(l, completion, _localizer.Format("settings.language.completion", ("percent", completion)));
        })];

    [RelayCommand]
    private void OpenLanguagesFolder()
    {
        if (LanguageCatalog?.EnsureUserDirectory() is { } folder)
        {
            OpenFolderRequested?.Invoke(this, folder);
        }
    }

    [RelayCommand]
    private void OpenTranslatingGuide() => OpenWebRequested?.Invoke(this, TranslatingGuide);

    /// <summary>Reads the language files again: a language added appears, a corrected text shows at once.</summary>
    [RelayCommand]
    private void ReloadLanguages()
    {
        if (LanguageCatalog is null)
        {
            return;
        }

        _localizer.Reload(LanguageCatalog.Discover());
        RefreshLanguages();
    }

    private void RefreshLanguages()
    {
        var loading = _loading;
        _loading = true;
        Languages = LanguageChoices();
        SelectedLanguage = Languages.FirstOrDefault(l => l.Code.Equals(_localizer.CurrentLanguage, StringComparison.OrdinalIgnoreCase));
        _loading = loading;
    }
}

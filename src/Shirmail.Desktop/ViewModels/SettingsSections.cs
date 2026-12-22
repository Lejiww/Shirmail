// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>The sections of the application settings, in the order of their list.</summary>
public enum SettingsSection
{
    General,
    Appearance,
    Notifications,
    Permissions,
    Reading,
    Writing,
    Shortcuts,
    Organize,
    Downloads,
    Accounts,
    Assistants,
    About,
}

/// <summary>Pages of the application the settings lead to.</summary>
public enum SettingsLink
{
    Templates,
    Rules,
    Senders,
    Cleanup,
    AddAccount,
    ManageAccounts,
}

/// <summary>
/// One section in the list of the settings: its icon, name and summary, and the words it is found by (its own
/// name and the names of its settings, in the language shown).
/// </summary>
public sealed partial class SettingsSectionViewModel : ObservableObject
{
    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;

    private readonly Localizer _localizer;
    private readonly string[] _searchKeys;

    public SettingsSectionViewModel(SettingsSection section, IconKind icon, Localizer localizer, params string[] searchKeys)
    {
        Section = section;
        Icon = icon;
        _localizer = localizer;
        _searchKeys = searchKeys;
    }

    public SettingsSection Section { get; }

    public IconKind Icon { get; }

    public string Title => _localizer[$"settings.section.{Section}"];

    public string Description => _localizer[$"settings.section.{Section}.text"];

    /// <summary>Shown in the list: the search finds something in it, or nothing is searched.</summary>
    [ObservableProperty]
    public partial bool IsMatch { get; set; } = true;

    /// <summary>Whether every word of <paramref name="search"/> is in this section's name, summary or settings (capitals and accents ignored).</summary>
    public bool Matches(string search)
    {
        var words = (search ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return true;
        }

        var texts = _searchKeys.Select(k => _localizer[k]).Append(Title).Append(Description).ToList();
        return words.All(w => texts.Any(t => Compare.IndexOf(t, w, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0));
    }

    /// <summary>The language changed: the name and summary are read again.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
    }
}

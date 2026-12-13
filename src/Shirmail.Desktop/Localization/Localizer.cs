// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.RegularExpressions;
using System.ComponentModel;
using System.Globalization;
using System.Text;

namespace Shirmail.Desktop.Localization;

/// <summary>
/// Resolves translation keys for the current language with fallback to English, then to
/// <c>[key]</c>. Raises <see cref="PropertyChanged"/> for the indexer when the language changes,
/// so every <c>{l:Tr}</c> binding refreshes live.
/// </summary>
public sealed partial class Localizer : INotifyPropertyChanged
{
    private const string IndexerName = "Item[]";

    private IReadOnlyDictionary<string, LanguageFile> _languages;
    private LanguageFile? _reference;
    private LanguageFile? _current;

    public Localizer(IReadOnlyDictionary<string, LanguageFile> languages, string languageCode)
    {
        ArgumentNullException.ThrowIfNull(languages);
        _languages = languages;
        _languages.TryGetValue(LanguageCatalog.ReferenceLanguage, out _reference);
        SetLanguage(languageCode);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Wording of the device Shirmail runs on ("phone"), or null on a computer. A key with a variant for it
    /// ("welcome.tagline.phone") is shown instead of the key itself: "this phone" rather than "this computer".
    /// </summary>
    public string? DeviceVariant { get; set; }

    /// <summary>
    /// A device without a keyboard (a phone): the shortcut a text names at its end, "Star (S)", "Undo (Ctrl+Z)",
    /// is left out, as nothing can press it.
    /// </summary>
    public bool HidesKeyboardShortcuts { get; set; }

    /// <summary>The instance used by XAML markup; set once by the application at startup.</summary>
    public static Localizer? Current { get; set; }

    /// <summary>Languages discovered from files, sorted by native name.</summary>
    public IReadOnlyList<LanguageInfo> AvailableLanguages =>
        [.. _languages.Values.Select(l => l.Info).OrderBy(l => l.NativeName, StringComparer.CurrentCultureIgnoreCase)];

    public string CurrentLanguage => _current?.Info.Code ?? LanguageCatalog.ReferenceLanguage;

    public CultureInfo Culture => _current?.Culture ?? CultureInfo.GetCultureInfo(LanguageCatalog.ReferenceLanguage);

    public string this[string key] => Get(key);

    /// <summary>Switches language; unknown codes fall back to English. Returns the code actually applied.</summary>
    public string SetLanguage(string? languageCode)
    {
        var next = languageCode is not null && _languages.TryGetValue(languageCode, out var found) ? found : _reference;
        if (!ReferenceEquals(next, _current))
        {
            _current = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(IndexerName));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
        }

        return CurrentLanguage;
    }

    /// <summary>
    /// Replaces the languages by those found again in the files (a translation added or changed): the current
    /// language stays if it still exists, every text shown is refreshed.
    /// </summary>
    public void Reload(IReadOnlyDictionary<string, LanguageFile> languages)
    {
        ArgumentNullException.ThrowIfNull(languages);
        var code = CurrentLanguage;
        _languages = languages;
        _languages.TryGetValue(LanguageCatalog.ReferenceLanguage, out _reference);
        _current = null;
        SetLanguage(code);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailableLanguages)));
    }

    /// <summary>
    /// The share of the English texts a language translates, from 0 to 100 (English: 100). Texts English leaves
    /// empty on purpose are not counted.
    /// </summary>
    public int Completion(string languageCode)
    {
        if (_reference is null || !_languages.TryGetValue(languageCode, out var language))
        {
            return 0;
        }

        var expected = _reference.Entries.Where(e => e.Value.PluralForms is not null || !string.IsNullOrEmpty(e.Value.Text)).Select(e => e.Key).ToList();
        if (expected.Count == 0 || ReferenceEquals(language, _reference))
        {
            return 100;
        }

        var translated = expected.Count(key => language.Entries.TryGetValue(key, out var value) && (value.PluralForms is not null || !string.IsNullOrEmpty(value.Text)));
        return translated * 100 / expected.Count;
    }

    public string Get(string key)
    {
        var value = Resolve(key);
        return value?.Text ?? value?.PluralForms?["other"] ?? Missing(key);
    }

    /// <summary>Replaces named placeholders such as <c>{host}</c>; values are inserted as plain text.</summary>
    public string Format(string key, params (string Name, object? Value)[] arguments) =>
        Substitute(Get(key), arguments);

    public string Plural(string key, long count, params (string Name, object? Value)[] arguments)
    {
        var value = Resolve(key);
        string template;
        if (value?.PluralForms is { } forms)
        {
            var category = PluralRules.Category(CurrentLanguage, count);
            template = forms.TryGetValue(category, out var form) ? form : forms["other"];
        }
        else
        {
            template = value?.Text ?? Missing(key);
        }

        // Large counts are written as the language groups digits (1,234 or 1 234).
        return Substitute(template, [("count", count.ToString("N0", Culture)), .. arguments]);
    }

    /// <summary>True when the key exists in the reference (English) file.</summary>
    public bool HasReferenceKey(string key) => _reference?.Entries.ContainsKey(key) == true;

    private static string Missing(string key) => $"[{key}]";

    private LocalizedValue? Resolve(string key)
    {
        if (DeviceVariant is { } variant && ResolveExact($"{key}.{variant}") is { } specific)
        {
            return specific;
        }

        var value = ResolveExact(key);
        return HidesKeyboardShortcuts && value is { Text: { } text } && ShortcutHint().Match(text) is { Success: true } hint
            ? value with { Text = text[..hint.Index] }
            : value;
    }

    /// <summary>A key or a combination in brackets at the end of a text: "(S)", "(Esc)", "(Ctrl+Shift+R)", "(Échap)".</summary>
    [GeneratedRegex(@"\s*\((?:(?:Ctrl|Shift|Maj|Alt|Cmd)\+)*(?:[A-Z0-9]|F[0-9]{1,2}|Esc|Enter|Del|Space|Tab|Échap|Entrée|Suppr|Espace)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex ShortcutHint();

    private LocalizedValue? ResolveExact(string key)
    {
        // An empty translation counts as missing: English shows instead (only English may be empty on purpose).
        if (_current is not null && _current.Entries.TryGetValue(key, out var value)
            && (value.Text is not "" || ReferenceEquals(_current, _reference)))
        {
            return value;
        }

        return _reference is not null && _reference.Entries.TryGetValue(key, out var fallback) ? fallback : null;
    }

    private string Substitute(string template, (string Name, object? Value)[] arguments)
    {
        if (arguments.Length == 0 || !template.Contains('{', StringComparison.Ordinal))
        {
            return template;
        }

        var builder = new StringBuilder(template.Length + 16);
        var i = 0;
        while (i < template.Length)
        {
            var open = template.IndexOf('{', i);
            var close = open < 0 ? -1 : template.IndexOf('}', open + 1);
            if (open < 0 || close < 0)
            {
                builder.Append(template, i, template.Length - i);
                break;
            }

            builder.Append(template, i, open - i);
            var name = template.AsSpan(open + 1, close - open - 1);
            var replaced = false;
            foreach (var (argName, argValue) in arguments)
            {
                if (name.Equals(argName, StringComparison.Ordinal))
                {
                    builder.Append(argValue is IFormattable formattable ? formattable.ToString(null, Culture) : argValue?.ToString());
                    replaced = true;
                    break;
                }
            }

            if (!replaced)
            {
                builder.Append(template, open, close - open + 1);
            }

            i = close + 1;
        }

        return builder.ToString();
    }
}

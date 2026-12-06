// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Localization;

public sealed partial class LocalizationTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "shirmail-lang-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private static LanguageFile Reference => TestLanguages.Discover()["en"];

    [Fact]
    public void English_is_shipped_and_is_the_default()
    {
        var localizer = TestLanguages.CreateLocalizer("en");
        Assert.Equal("en", localizer.CurrentLanguage);
        Assert.Equal("New message", localizer["nav.compose"]);
        Assert.Equal("en", new Localizer(TestLanguages.Discover(), "xx").CurrentLanguage);
    }

    [Fact]
    public void The_wording_of_the_device_is_used_when_a_key_has_one()
    {
        var localizer = TestLanguages.CreateLocalizer("en");
        Assert.Equal("Kept on this computer", localizer["welcome.feature.local"]);

        localizer.DeviceVariant = "phone";
        Assert.Equal("Kept on this phone", localizer["welcome.feature.local"]);
        Assert.Equal("New message", localizer["nav.compose"]); // no variant: the key itself
    }

    [Fact]
    public void Without_a_keyboard_the_shortcuts_named_in_texts_are_left_out()
    {
        var localizer = TestLanguages.CreateLocalizer("en");
        Assert.Equal("Refresh (F5)", localizer["list.refresh"]);

        localizer.HidesKeyboardShortcuts = true;
        Assert.Equal("Refresh", localizer["list.refresh"]);
        Assert.Equal("Mark as read / unread", localizer["action.toggleRead"]);
        Assert.Equal("Star / unstar", localizer["action.toggleStar"]);
        Assert.Equal("Your name (optional)", localizer["account.field.displayName.optional"]); // not a key

        localizer.SetLanguage("fr");
        Assert.Equal("Le lire en entier", localizer["triage.open"]);
    }

    [Fact]
    public void Languages_are_discovered_from_files_not_from_code()
    {
        Directory.CreateDirectory(_temp);
        File.WriteAllText(Path.Combine(_temp, "de.json"), """{ "$meta": { "code": "de", "name": "German", "nativeName": "Deutsch" }, "nav.compose": "Neue Nachricht" }""");
        var languages = new LanguageCatalog([TestLanguages.ShippedDirectory, _temp], NullLogger<LanguageCatalog>.Instance).Discover();
        var localizer = new Localizer(languages, "de");

        Assert.Contains(localizer.AvailableLanguages, l => l.Code == "de" && l.NativeName == "Deutsch");
        Assert.Equal("Neue Nachricht", localizer["nav.compose"]);
        Assert.Equal("Add account", localizer["nav.addAccount"]); // falls back to English
    }

    [Fact]
    public void Empty_translations_fall_back_to_english_and_hidden_characters_are_removed()
    {
        Directory.CreateDirectory(_temp);
        File.WriteAllText(Path.Combine(_temp, "de.json"), """
            { "$meta": { "code": "de", "name": "German", "nativeName": "Deutsch" },
              "nav.compose": "",
              "nav.addAccount": "‮Konto​ hinzufügen\u0007",
              "nav.mail": "⁧⁩" }
            """);
        var localizer = new Localizer(new LanguageCatalog([TestLanguages.ShippedDirectory, _temp], NullLogger<LanguageCatalog>.Instance).Discover(), "de");

        Assert.Equal("New message", localizer["nav.compose"]);
        Assert.Equal("Konto hinzufügen", localizer["nav.addAccount"]);
        Assert.Equal("Mail", localizer["nav.mail"]);
        Assert.Equal(string.Empty, localizer["compose.error.Valid"]); // empty on purpose in English
        Assert.Equal("‏a‍b", LanguageFile.Clean("‏a‍b")); // marks real scripts need are kept
    }

    [Fact]
    public void Language_files_that_are_links_or_too_large_are_ignored()
    {
        Directory.CreateDirectory(_temp);
        var large = Path.Combine(_temp, "big.json");
        File.WriteAllText(large, """{ "$meta": { "code": "big", "name": "Big", "nativeName": "Big" }, "x": " """ + new string('a', LanguageFile.MaxBytes) + "\" }");
        var real = Path.Combine(_temp, "real");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, "it.json"), """{ "$meta": { "code": "it", "name": "Italian", "nativeName": "Italiano" }, "nav.compose": "Nuovo" }""");
        var linked = true;
        try
        {
            File.CreateSymbolicLink(Path.Combine(_temp, "it.json"), Path.Combine(real, "it.json"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            linked = false; // Windows without the right to create links
        }

        var languages = new LanguageCatalog([TestLanguages.ShippedDirectory, _temp], NullLogger<LanguageCatalog>.Instance).Discover();

        Assert.False(languages.ContainsKey("big"));
        if (linked)
        {
            Assert.False(languages.ContainsKey("it"));
        }
    }

    [Fact]
    public void User_file_overrides_shipped_entries_key_by_key()
    {
        Directory.CreateDirectory(_temp);
        File.WriteAllText(Path.Combine(_temp, "en.json"), """{ "$meta": { "code": "en", "name": "English", "nativeName": "English" }, "nav.compose": "Write" }""");
        var localizer = new Localizer(new LanguageCatalog([TestLanguages.ShippedDirectory, _temp], NullLogger<LanguageCatalog>.Instance).Discover(), "en");

        Assert.Equal("Write", localizer["nav.compose"]);
        Assert.Equal("Add account", localizer["nav.addAccount"]);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "nav.compose": "x" }""")]
    [InlineData("""{ "$meta": { "code": "it", "nativeName": "Italiano" } }""")]
    [InlineData("""{ "$meta": { "code": "zz-ZZ", "nativeName": "Nowhere" } }""")]
    public void Invalid_files_are_ignored(string content)
    {
        Directory.CreateDirectory(_temp);
        File.WriteAllText(Path.Combine(_temp, "zz-ZZ.json"), content);
        var languages = new LanguageCatalog([_temp], NullLogger<LanguageCatalog>.Instance).Discover();
        Assert.Empty(languages);
    }

    [Fact]
    public void Oversized_file_is_rejected()
    {
        var bytes = Encoding.UTF8.GetBytes("{\"$meta\":{\"code\":\"en\",\"nativeName\":\"English\"},\"k\":\"" + new string('a', LanguageFile.MaxBytes) + "\"}");
        Assert.Null(LanguageFile.TryParse(bytes, "en", out var error));
        Assert.Equal("file too large", error);
    }

    [Fact]
    public void Missing_keys_are_visible_instead_of_empty() =>
        Assert.Equal("[does.not.exist]", TestLanguages.CreateLocalizer("en")["does.not.exist"]);

    [Fact]
    public void Placeholders_are_inserted_as_plain_text()
    {
        var localizer = TestLanguages.CreateLocalizer("en");
        var text = localizer.Format("probe.incoming", ("result", "{0} <b>{result}</b>"));
        Assert.Equal("Incoming (IMAP): {0} <b>{result}</b>", text);
    }

    [Theory]
    [InlineData("en", 1, "one")]
    [InlineData("en", 0, "other")]
    [InlineData("fr", 0, "one")]
    [InlineData("fr", 2, "other")]
    [InlineData("ru", 21, "one")]
    [InlineData("ru", 22, "few")]
    [InlineData("ru", 25, "many")]
    [InlineData("pl", 12, "many")]
    [InlineData("ja", 1, "other")]
    public void Plural_categories_follow_cldr(string language, long count, string expected) =>
        Assert.Equal(expected, PluralRules.Category(language, count));

    [Fact]
    public void Switching_language_raises_indexer_change_and_falls_back_to_english_for_unknown_codes()
    {
        var localizer = TestLanguages.CreateLocalizer("en");
        var changes = new List<string?>();
        localizer.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Assert.Equal("fr", localizer.SetLanguage("fr"));
        Assert.Equal("Nouveau message", localizer["nav.compose"]);
        Assert.Contains("Item[]", changes);
        Assert.Equal("en", localizer.SetLanguage("xx"));
    }

    [Fact]
    public void Every_shipped_translation_matches_the_reference_keys_and_placeholders()
    {
        var reference = Reference;
        foreach (var language in TestLanguages.Discover().Values.Where(l => l.Info.Code != "en"))
        {
            foreach (var (key, value) in language.Entries)
            {
                Assert.True(reference.Entries.ContainsKey(key), $"{language.Info.Code}: unknown key '{key}'");
                Assert.Equal(Placeholders(reference.Entries[key]), Placeholders(value));
            }
        }
    }

    [Fact]
    public void Every_key_used_in_xaml_and_code_exists_in_english()
    {
        var root = RepositoryRoot();
        var desktop = Path.Combine(root, "src", "Shirmail.Desktop");
        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in SourceFiles(desktop, "*.axaml"))
        {
            foreach (Match m in XamlKey().Matches(File.ReadAllText(file)))
            {
                used.Add(m.Groups["key"].Value);
            }
        }

        foreach (var file in SourceFiles(desktop, "*.cs"))
        {
            foreach (Match m in CodeKey().Matches(File.ReadAllText(file)))
            {
                used.Add(m.Groups["key"].Value);
            }
        }

        Assert.NotEmpty(used);
        var missing = used.Where(k => !Reference.Entries.ContainsKey(k)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Keys_built_from_enums_exist_in_english()
    {
        var expected = new List<string>();
        expected.AddRange(Enum.GetValues<ProbeOutcome>().Select(o => $"probe.outcome.{o}"));
        expected.AddRange(Enum.GetValues<TransportSecurity>().Select(s => $"account.security.{s}"));
        expected.AddRange(Enum.GetValues<AppTheme>().Select(t => $"settings.theme.{t}"));
        expected.AddRange(Enum.GetValues<UiDensity>().Select(d => $"settings.density.{d}"));
        expected.AddRange(new[] { "Account.EmailAddress", "Account.UserName", "Account.Password", "Account.DisplayName" }.Select(k => $"account.invalid.{k}"));
        foreach (var role in new[] { ServerRole.Incoming, ServerRole.Outgoing })
        {
            expected.AddRange(new[] { AccountField.Host, AccountField.Port, AccountField.Security }.Select(f => $"account.invalid.{role}.{f}"));
        }

        Assert.All(expected, k => Assert.True(Reference.Entries.ContainsKey(k), k));
    }

    [Fact]
    public void Xaml_contains_no_hard_coded_user_visible_text()
    {
        var offenders = new List<string>();
        foreach (var file in SourceFiles(Path.Combine(RepositoryRoot(), "src", "Shirmail.Desktop"), "*.axaml"))
        {
            foreach (Match m in VisibleAttribute().Matches(File.ReadAllText(file)))
            {
                var value = m.Groups["value"].Value;
                if (value.Length > 0 && !value.StartsWith('{'))
                {
                    offenders.Add($"{Path.GetFileName(file)}: {m.Value}");
                }
            }
        }

        Assert.Empty(offenders);
    }

    private static string Placeholders(LocalizedValue value)
    {
        var text = value.Text ?? value.PluralForms!["other"];
        return string.Join(',', PlaceholderPattern().Matches(text).Select(m => m.Value).Where(p => p != "{count}").Order(StringComparer.Ordinal));
    }

    private static IEnumerable<string> SourceFiles(string directory, string pattern) =>
        Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    internal static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shirmail.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [GeneratedRegex(@"\{l:Tr (?<key>[A-Za-z0-9_.]+)\}")]
    private static partial Regex XamlKey();

    [GeneratedRegex(@"(?:_localizer|localizer|Localizer)(?:\[|\.Format\(|\.Plural\(|\.Get\()""(?<key>[A-Za-z0-9_.]+)""")]
    private static partial Regex CodeKey();

    [GeneratedRegex(@"\s(?:Text|Content|Header|Title|PlaceholderText|Watermark|ToolTip\.Tip|AutomationProperties\.Name)=""(?<value>[^""]*)""")]
    private static partial Regex VisibleAttribute();

    [GeneratedRegex(@"\{[A-Za-z0-9_]+\}")]
    private static partial Regex PlaceholderPattern();
}

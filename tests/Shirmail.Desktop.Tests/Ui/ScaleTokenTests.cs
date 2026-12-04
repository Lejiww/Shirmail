// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.RegularExpressions;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The sizes of Tokens.axaml and the runtime rescaling of AppearanceService must not drift apart.</summary>
public sealed partial class ScaleTokenTests
{
    [Fact]
    public void Appearance_service_uses_the_base_sizes_of_the_tokens()
    {
        var path = Path.Combine(Localization.LocalizationTests.RepositoryRoot(), "src", "Shirmail.Desktop", "Themes", "Tokens.axaml");
        var tokens = DoubleToken().Matches(File.ReadAllText(path))
            .ToDictionary(m => m.Groups["key"].Value, m => double.Parse(m.Groups["value"].Value, CultureInfo.InvariantCulture), StringComparer.Ordinal);

        var expected = AppearanceService.TextSizes
            .Concat(AppearanceService.ControlSizes)
            .Concat(AppearanceService.DensitySizes.Select(d => (d.Key, Base: d.Comfortable)));
        Assert.All(expected, size =>
        {
            Assert.True(tokens.TryGetValue(size.Key, out var value), $"{size.Key} is missing from Tokens.axaml");
            Assert.Equal(size.Base, value);
        });
    }

    [Fact]
    public void Icons_in_views_take_their_size_from_a_token_that_follows_the_text_size()
    {
        var desktop = Path.Combine(Localization.LocalizationTests.RepositoryRoot(), "src", "Shirmail.Desktop");
        var scaled = AppearanceService.TextSizes.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var literals = new List<string>();
        var unknown = new List<string>();
        foreach (var file in Directory.EnumerateFiles(desktop, "*.axaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            literals.AddRange(LiteralIconSize().Matches(text).Select(m => $"{name}: {m.Value}"));
            unknown.AddRange(IconSizeKey().Matches(text).Select(m => m.Groups["key"].Value).Where(k => !scaled.Contains(k)).Select(k => $"{name}: {k}"));
        }

        Assert.True(literals.Count == 0, "Icon sizes written as numbers: " + string.Join(", ", literals));
        Assert.True(unknown.Count == 0, "Icon size keys that do not follow the text size: " + string.Join(", ", unknown));
    }

    [GeneratedRegex("""<sys:Double x:Key="(?<key>[^"]+)">(?<value>[0-9.]+)</sys:Double>""")]
    private static partial Regex DoubleToken();

    /// <summary><c>{ui:Icon Kind, Size=12}</c>, or an <c>IconView</c> with a numeric <c>FontSize</c>.</summary>
    [GeneratedRegex("""\{ui:Icon [^}]*(?<![A-Za-z.])Size=[0-9.]+|<ui:IconView\b[^>]*\bFontSize="[0-9.]+""")]
    private static partial Regex LiteralIconSize();

    /// <summary>The size key of <c>{ui:Icon Kind, SizeKey=…}</c> or of an <c>IconView</c> FontSize resource.</summary>
    [GeneratedRegex("""\{ui:Icon [^}]*SizeKey=(?<key>[A-Za-z.]+)|<ui:IconView\b[^>]*\bFontSize="\{DynamicResource (?<key>[A-Za-z.]+)\}""")]
    private static partial Regex IconSizeKey();
}

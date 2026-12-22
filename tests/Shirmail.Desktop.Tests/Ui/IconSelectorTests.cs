// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// An icon is styled as a text block (its style key): a selector written for its own type compiles, but never matches.
/// </summary>
public sealed class IconSelectorTests
{
    [Fact]
    public void No_style_selects_icons_by_their_type()
    {
        var offenders = Directory.EnumerateFiles(Path.Combine(Localization.LocalizationTests.RepositoryRoot(), "src"), "*.axaml", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Where(f => File.ReadAllText(f).Contains("|IconView", StringComparison.Ordinal))
            .Select(Path.GetFileName);
        Assert.Empty(offenders);
    }
}

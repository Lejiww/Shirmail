// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Desktop;
using Shirmail.Desktop.Localization;

[assembly: AvaloniaTestApplication(typeof(Shirmail.Desktop.Tests.TestAppBuilder))]

namespace Shirmail.Desktop.Tests;

/// <summary>Headless Avalonia with real Skia rendering so screenshots match the desktop output.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        Localizer.Current = TestLanguages.CreateLocalizer("en");
        return AppBuilder.Configure(() => new ShirmailApp())
            .UseSkia()
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}

internal static class TestLanguages
{
    public static string ShippedDirectory => Path.Combine(AppContext.BaseDirectory, "languages");

    public static IReadOnlyDictionary<string, LanguageFile> Discover() =>
        new LanguageCatalog([ShippedDirectory], NullLogger<LanguageCatalog>.Instance).Discover();

    public static Localizer CreateLocalizer(string language) => new(Discover(), language);
}

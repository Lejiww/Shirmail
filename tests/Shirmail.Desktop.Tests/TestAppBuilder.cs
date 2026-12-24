// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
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
        var builder = AppBuilder.Configure(() => new ShirmailApp())
            .UseSkia()
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
        var startPlatform = builder.WindowingSubsystemInitializer!;
        return builder.UseWindowingSubsystem(
            () =>
            {
                ClaimInterfaceThread();
                startPlatform();
            },
            builder.WindowingSubsystemName!);
    }

    /// <summary>
    /// Each test has a dispatcher of its own, made by the first thread that asks for one. Work that the last test left
    /// running may be that first thread, and its synchronization context may still be there: the test would then fail
    /// ("a different thread owns it"), or wait for ever for what is posted to a dispatcher that has ended.
    /// </summary>
    private static void ClaimInterfaceThread()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        while (!Dispatcher.UIThread.CheckAccess())
        {
            ForgetDispatchers(null);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ResetBeforeUnitTests")]
    private static extern void ForgetDispatchers(Dispatcher? ofType);
}

internal static class TestLanguages
{
    public static string ShippedDirectory => Path.Combine(AppContext.BaseDirectory, "languages");

    public static IReadOnlyDictionary<string, LanguageFile> Discover() =>
        new LanguageCatalog([ShippedDirectory], NullLogger<LanguageCatalog>.Instance).Discover();

    public static Localizer CreateLocalizer(string language) => new(Discover(), language);
}

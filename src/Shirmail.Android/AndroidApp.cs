// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Avalonia.Logging;
using Avalonia.Media;
using Shirmail.Desktop;

namespace Shirmail.Android;

[Application]
public sealed class AndroidApp : AvaloniaAndroidApplication<ShirmailApp>
{
#if DEBUG
    private const LogEventLevel LogLevel = LogEventLevel.Warning;
#else
    // A page is full of bindings with nothing to show yet: written to the log of the phone, one line each, they slow
    // its opening down. Worth reading while developing only.
    private const LogEventLevel LogLevel = LogEventLevel.Error;
#endif

    public AndroidApp(IntPtr javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CreateAppBuilder() =>
        AppBuilder.Configure(() => new ShirmailApp(AndroidComposition.CreateStartup(this))).UseAndroid();

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder)
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
            .LogToTrace(LogLevel);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Storage;
using Shirmail.Application.Calendar;
using Shirmail.Application.Compose;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Composition;
using Shirmail.Desktop;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Infrastructure.Calendar;
using Shirmail.Infrastructure.Mail;
using Shirmail.Infrastructure.Mail.Discovery;
using Shirmail.Infrastructure.Platform;
using Shirmail.Infrastructure.Platform.Logging;
using Shirmail.Infrastructure.Platform.OAuth;
using Shirmail.Infrastructure.Platform.Secrets;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.App;

/// <summary>Composition root: the only place that knows every layer.</summary>
internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var paths = AppDataPaths.ForCurrentUser();

        // "shirmail mcp": started by an assistant, relays it to the running Shirmail (started in the background if
        // needed). No window, no lock taken, nothing written to standard output but the protocol.
        if (args.Length > 0 && string.Equals(args[0], Shirmail.Infrastructure.Platform.Assistants.AssistantPipe.Command, StringComparison.OrdinalIgnoreCase))
        {
            // The installer replacing the program ends the relay: it has no window the installer could close.
            using var relayQuit = QuitSignal.Create();
            relayQuit?.OnRequested(() => Environment.Exit(0));
            return RelayAssistant(paths);
        }

        // Taken before anything opens the logs, the credential store or the database: a second launch
        // touches none of them. It shows the running Shirmail instead, unless the system made it at sign-in.
        var background = args.Contains(StartupRegistration.BackgroundArgument, StringComparer.OrdinalIgnoreCase);
        using var instance = SingleInstance.Acquire(paths.Root, activateRunning: !background);
        if (instance is null)
        {
            return 0;
        }

        using var services = ConfigureServices(paths);
        using var quit = QuitSignal.Create();

        // Compiles the HTML parser and sanitizer while the window opens (first message shown at once).
        _ = MailContentWarmUp.RunAsync();
        var startup = CreateStartup(services) with { Activation = instance, StartsInBackground = background, QuitRequest = quit };
        StartupTimeline.Mark("preferences and languages loaded");
        return BuildAvaloniaApp(() => new ShirmailApp(startup)).StartWithClassicDesktopLifetime(args);
    }

    private static int RelayAssistant(AppDataPaths paths)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        // Shirmail is started only if it would listen: otherwise the assistant is told at once what to do.
        var preferences = new JsonPreferencesStore(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonPreferencesStore>.Instance).LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        return Shirmail.Infrastructure.Platform.Assistants.AssistantPipe.RelayAsync(paths.Root, input, output, () => preferences.AssistantsEnabled && StartInBackground(), CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Starts this program in the background (as at sign-in): it opens no window and listens for assistants.</summary>
    private static bool StartInBackground()
    {
        if (Environment.ProcessPath is not { } program)
        {
            return false;
        }

        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false };
            info.ArgumentList.Add(StartupRegistration.BackgroundArgument);
            using var process = System.Diagnostics.Process.Start(info);
            return process is not null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Used by the Avalonia previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(() => new ShirmailApp());

    internal static AppBuilder BuildAvaloniaApp(Func<ShirmailApp> factory) =>
        AppBuilder.Configure(factory)
            .UsePlatformDetect()
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
            .AfterSetup(_ => CaptionCursor.Install())
            .LogToTrace();

    internal static ServiceProvider ConfigureServices(AppDataPaths paths)
    {
        var services = new ServiceCollection();
        services.AddShirmailCore(paths, AppContext.BaseDirectory);

        // Adapters of the desktop systems
        services.AddSingleton(SecretVaultFactory.CreateForCurrentPlatform());
        services.AddSingleton<IFileDialogs, AvaloniaFileDialogs>();
        services.AddSingleton(Shirmail.Infrastructure.Platform.Notifications.DesktopNotifierFactory.CreateForCurrentPlatform());
        services.AddSingleton<INetworkMonitor, SystemNetworkMonitor>();
        services.AddSingleton(StartupRegistration.CreateForCurrentPlatform());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// ships with the application and the platform backend registers; a runtime failure later falls
    /// back to plain text for that message. SHIRMAIL_PLAIN_EDITOR=1 forces plain text.
    /// </summary>
    private static HtmlEditorSupport CreateHtmlEditorSupport(AppDataPaths paths, ILogger logger)
    {
        var page = Path.Combine(AppContext.BaseDirectory, "editor", "editor.html");
        if (Environment.GetEnvironmentVariable("SHIRMAIL_PLAIN_EDITOR") == "1" || !File.Exists(page)
            || !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
        {
            return HtmlEditorSupport.Unavailable;
        }

        try
        {
            NativeWebView.Core.NativeWebViewRuntime.EnsureCurrentPlatformRegistered();
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or DllNotFoundException or TypeLoadException or System.Reflection.TargetInvocationException)
        {
            LogEditorUnavailable(logger, ex.GetType().Name);
            return HtmlEditorSupport.Unavailable;
        }

        // Received messages too; SHIRMAIL_HTML_RENDERER=1 keeps the built-in renderer.
        var reader = Path.Combine(AppContext.BaseDirectory, "reader", "reader.html");
        var useReader = File.Exists(reader) && Environment.GetEnvironmentVariable("SHIRMAIL_HTML_RENDERER") != "1";
        return new HtmlEditorSupport(true, page, Path.Combine(paths.Root, "WebView"), useReader ? reader : null) { ShowsPdf = !OperatingSystem.IsLinux() };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Formatted editor unavailable: web view platform not registered ({ExceptionType})")]
    private static partial void LogEditorUnavailable(ILogger logger, string exceptionType);


    private static DesktopStartup CreateStartup(IServiceProvider services) =>
        ShirmailComposition.CreateStartup(
            services,
            CreateHtmlEditorSupport(services.GetRequiredService<AppDataPaths>(), services.GetRequiredService<ILoggerFactory>().CreateLogger("Shirmail.App.HtmlEditor")));
}

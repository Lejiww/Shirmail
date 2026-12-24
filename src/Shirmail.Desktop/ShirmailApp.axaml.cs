// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;

namespace Shirmail.Desktop;

/// <summary>Everything the UI needs at startup, prepared by the composition root.</summary>
/// <param name="Tray">The platform's own notification-area icon (Windows), or null to use Avalonia's (macOS, Linux).</param>
/// <param name="Activation">Tells when Shirmail is launched again: the window then comes back.</param>
/// <param name="StartsInBackground">Launched by the system at sign-in: no window is shown when a notification-area icon exists.</param>
public sealed record DesktopStartup(
    Localizer Localizer,
    PreferencesSession Preferences,
    AppearanceService Appearance,
    Func<ShellViewModel> CreateShell,
    ISystemTray? Tray = null,
    IAppActivation? Activation = null,
    bool StartsInBackground = false)
{
    /// <summary>Builds the single full-screen view of a phone or tablet (Android, iOS), where there are no windows.</summary>
    public Func<ShellViewModel, Control>? CreateSingleView { get; init; }

    /// <summary>Tells when Shirmail must end (its installer replaces it): it quits as from the notification-area menu.</summary>
    public IAppActivation? QuitRequest { get; init; }

    /// <summary>
    /// Told once the shell of a single view exists, with what starts it: called by the host (on the UI thread) to run
    /// Shirmail with nothing on screen. The view starts it as well when it is shown; it starts only once.
    /// </summary>
    public Action<ShellViewModel, Func<Task>>? ShellCreated { get; init; }
}

public sealed partial class ShirmailApp : Avalonia.Application
{
    /// <summary>
    /// The loading screen stays at least this long, so that its arrival (logo and texts, 0.65 s) is not cut
    /// short when the local data opens at once.
    /// </summary>
    public static readonly TimeSpan MinimumLoadingScreen = TimeSpan.FromMilliseconds(650);

    private readonly DesktopStartup? _startup;

    /// <summary>Used by the XAML previewer only.</summary>
    public ShirmailApp()
    {
    }

    public ShirmailApp(DesktopStartup startup)
    {
        _startup = startup;
    }

    public override void Initialize()
    {
        if (_startup is not null)
        {
            Localizer.Current = _startup.Localizer;
        }

        SpokenNames.Install();
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (_startup is not null)
        {
            StartupTimeline.Mark("interface framework ready");
            _startup.Appearance.Apply(_startup.Preferences.Current);
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var shell = _startup.CreateShell();
                ReportUnexpectedErrors(shell);
                var window = new MainWindow { DataContext = shell };
                StartupTimeline.Mark("main window built");
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
                shell.QuitRequested += (_, _) => window.Close();
                SetUpTray(desktop, shell);
                ShowWhenLaunchedAgain(shell, window);

                // Shirmail's own notifications, in the corner of the screen (their duration is set per kind).
                var popups = new NotificationPopupHost(shell.Popups);
                desktop.Exit += (_, _) => popups.Dispose();
                if (_startup.StartsInBackground && shell.TrayAvailable)
                {
                    // The lifetime shows the main window it knows when it starts: this one is given to it
                    // afterwards, and stays hidden until its icon or a new launch asks for it.
                    Dispatcher.UIThread.Post(() =>
                    {
                        desktop.MainWindow = window;
                        UiTasks.Observe(InitializeShellAsync(shell));
                    });
                }
                else
                {
                    shell.IsStarting = true;
                    desktop.MainWindow = window;
                    window.Opened += OnFirstOpened;

                    void OnFirstOpened(object? sender, EventArgs e)
                    {
                        window.Opened -= OnFirstOpened;
                        UiTasks.Observe(InitializeShellAsync(shell));
                    }
                }
            }
            else if (ApplicationLifetime is ISingleViewApplicationLifetime single && _startup.CreateSingleView is { } createView)
            {
                var shell = _startup.CreateShell();
                ReportUnexpectedErrors(shell);
                shell.IsStarting = true;
                Task? starting = null;
                Task StartOnceAsync() => starting ??= InitializeShellAsync(shell);
                _startup.ShellCreated?.Invoke(shell, StartOnceAsync);
                var view = createView(shell);
                StartupTimeline.Mark("main view built");
                single.MainView = view;
                view.AttachedToVisualTree += OnAttached;

                void OnAttached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
                {
                    view.AttachedToVisualTree -= OnAttached;
                    UiTasks.Observe(StartOnceAsync());
                }
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Last line of defence: an exception no command caught (a disk or database error during an
    /// action) is logged without its message and reported to the user, instead of closing the application.
    /// Fatal runtime failures are left alone.
    /// </summary>
    private static void ReportUnexpectedErrors(ShellViewModel shell)
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            if (e.Exception is OutOfMemoryException or InsufficientExecutionStackException or AccessViolationException)
            {
                return;
            }

            UiTasks.ReportUnhandled(e.Exception);
            shell.ReportUnexpectedError();
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Trace.TraceError("Unobserved task exception: {0}", e.Exception.InnerException?.GetType().FullName);
            e.SetObserved();
        };
    }

    /// <summary>Shirmail launched again while it runs: its window comes back, wherever it was (hidden, minimized, behind).</summary>
    private void ShowWhenLaunchedAgain(ShellViewModel shell, MainWindow window)
    {
        var closed = false;
        window.Closed += (_, _) => closed = true;
        _startup!.Activation?.OnRequested(() => Dispatcher.UIThread.Post(() =>
        {
            if (!closed)
            {
                shell.ShowWindowCommand.Execute(null);
            }
        }));

        // The installer is about to replace Shirmail: it ends for real, drafts saved, even from the notification area.
        _startup.QuitRequest?.OnRequested(() => Dispatcher.UIThread.Post(() =>
        {
            if (!closed)
            {
                shell.QuitCommand.Execute(null);
            }
        }));
    }

    /// <summary>
    /// The notification-area icon: it brings the window back and opens a menu (open, new message, check
    /// mail, quit), so that closing the window can keep Shirmail running. Windows uses its own icon, which
    /// also carries the notifications; macOS and Linux use Avalonia's icon with a native menu.
    /// </summary>
    private void SetUpTray(IClassicDesktopStyleApplicationLifetime desktop, ShellViewModel shell)
    {
        if (_startup!.Tray is { } tray)
        {
            tray.ShowIcon(shell.WindowTitle);
            shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ShellViewModel.WindowTitle))
                {
                    tray.ShowIcon(shell.WindowTitle);
                }
            };
            tray.Activated += (_, _) => shell.ShowWindowCommand.Execute(null);
            tray.MenuRequested += (_, e) => new TrayMenuWindow { DataContext = shell }.ShowAt(new PixelPoint(e.X, e.Y));
            desktop.Exit += (_, _) => tray.HideIcon();
            shell.TrayAvailable = true;
            return;
        }

        if (!NativeTrayExpected())
        {
            return;
        }

        var localizer = _startup.Localizer;
        NativeMenuItem Item(string key, System.Windows.Input.ICommand command) => new(localizer[key]) { Command = command };
        var open = Item("tray.open", shell.ShowWindowCommand);
        var compose = Item("tray.newMessage", shell.NewMessageCommand);
        var check = Item("tray.checkMail", shell.SyncNowCommand);
        var quit = Item("tray.quit", shell.QuitCommand);
        var menu = new NativeMenu { Items = { open, compose, check, new NativeMenuItemSeparator(), quit } };
        using var picture = AssetLoader.Open(new Uri("avares://Shirmail.Desktop/Assets/Icons/shirmail-256.png"));
        var icon = new TrayIcon { Icon = new WindowIcon(picture), ToolTipText = shell.WindowTitle, Menu = menu };
        icon.Clicked += (_, _) => shell.ShowWindowCommand.Execute(null);
        TrayIcon.SetIcons(this, [icon]);
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.WindowTitle))
            {
                icon.ToolTipText = shell.WindowTitle;
            }
        };
        localizer.PropertyChanged += (_, _) =>
        {
            open.Header = localizer["tray.open"];
            compose.Header = localizer["tray.newMessage"];
            check.Header = localizer["tray.checkMail"];
            quit.Header = localizer["tray.quit"];
        };

        // macOS: a click on the Dock icon brings the hidden window back.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Reopen)
                {
                    shell.ShowWindowCommand.Execute(null);
                }
            };
        }

        shell.TrayAvailable = true;
    }

    /// <summary>
    /// Whether an icon of the notification area will be visible: always on macOS (menu bar); on Linux,
    /// not under GNOME, which shows no such icon without an extension (the window would be unreachable).
    /// </summary>
    private static bool NativeTrayExpected()
    {
        if (OperatingSystem.IsMacOS())
        {
            return true;
        }

        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty;
        return desktop.Length > 0 && !desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task InitializeShellAsync(ShellViewModel shell)
    {
        StartupTimeline.Mark("window shown");
        var started = Stopwatch.GetTimestamp();
        var initializing = shell.InitializeAsync(CancellationToken.None);

        // The loading screen leaves as soon as the mail stored on this computer is shown: the servers are
        // read behind it, with the usual synchronization indicator.
        await Task.WhenAny(initializing, shell.ShownFromCache);
        if (shell.IsStarting)
        {
            var remaining = MinimumLoadingScreen - Stopwatch.GetElapsedTime(started);
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining);
            }

            shell.IsStarting = false;
            StartupTimeline.Mark("loading screen left");
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await initializing;
                if (attempt > 0)
                {
                    LogStartupRecovered(attempt);
                    shell.ClearStartupError();
                }

                return;
            }
#pragma warning disable CA1031 // UI boundary: any startup failure is shown instead of crashing silently.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogStartupFailed(ex.GetType().FullName ?? ex.GetType().Name, ex.InnerException?.GetType().FullName ?? "none", attempt);
                shell.ShowStartupError(ex);
                if (attempt >= StartupRetryDelays.Length)
                {
                    return;
                }
            }

            // Launched with Windows, the local data can be out of reach for a moment (credential store not
            // answering yet, file held by another program): it is opened again, without asking.
            await Task.Delay(StartupRetryDelays[attempt]);
            initializing = shell.InitializeAsync(CancellationToken.None);
        }
    }

    /// <summary>Waits before each new attempt to open the local data after a failure at launch (about four minutes in all).</summary>
    private static readonly TimeSpan[] StartupRetryDelays =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120)];

    private static void LogStartupFailed(string exceptionType, string innerType, int attempt)
    {
        if (UiTasks.Logger is { } logger)
        {
            LogStartupFailed(logger, exceptionType, innerType, attempt);
        }
        else
        {
            Trace.TraceWarning("Local data could not be opened at launch: {0} ({1}), attempt {2}", exceptionType, innerType, attempt);
        }
    }

    private static void LogStartupRecovered(int attempt)
    {
        if (UiTasks.Logger is { } logger)
        {
            LogStartupRecovered(logger, attempt);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Local data could not be opened at launch: {ExceptionType} (inner {InnerType}), attempt {Attempt}")]
    private static partial void LogStartupFailed(ILogger logger, string exceptionType, string innerType, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Local data opened at launch after {Attempt} new attempts")]
    private static partial void LogStartupRecovered(ILogger logger, int attempt);
}

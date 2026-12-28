// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shirmail.Android.Platform;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Application.Contacts;
using Shirmail.Application.Mail;
using Shirmail.Application.Preferences;
using Shirmail.Composition;
using Shirmail.Desktop;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Infrastructure.Mail.Discovery;
using Shirmail.Infrastructure.Platform;
using Shirmail.Infrastructure.Platform.OAuth;
using Shirmail.Mobile.Views;

namespace Shirmail.Android;

/// <summary>Composition root of the Android application: the shared services and the adapters of Android.</summary>
internal static class AndroidComposition
{
    private static ServiceProvider? _services;

    /// <summary>What the application was started with (also when Android started it only to check the mail).</summary>
    internal static DesktopStartup? Startup { get; private set; }

    /// <summary>The shell, once Avalonia has built it; it starts working when its view is shown, or out of sight (<see cref="CatchUpAsync"/>).</summary>
    internal static ShellViewModel? Shell { get; private set; }

    // Starts the shell (on the UI thread, once).
    private static Func<Task>? _startShell;

    /// <summary>What the phone allows the mail to use.</summary>
    internal static MailPace? Pace { get; private set; }

    /// <summary>Shirmail comes on screen, or leaves it.</summary>
    internal static void SetInSight(bool isInSight)
    {
        if (Shell is { } shell)
        {
            shell.IsWindowActive = isInSight;
        }

        if (Pace is { } pace)
        {
            pace.IsInSight = isInSight;
        }
    }

    /// <summary>Shirmail is at work, on screen or not, or its screen is starting it.</summary>
    internal static bool IsRunning => Shell is { IsStarting: false } || MainActivity.Current is not null;

    /// <summary>The permissions of the phone, read again each time Shirmail comes back on screen.</summary>
    internal static AndroidPermissions? Permissions { get; private set; }

    /// <summary>
    /// Android woke Shirmail up out of sight: what is due is done. Stopped meanwhile, Shirmail starts with nothing on
    /// screen, as on a computer behind its notification-area icon: it reads the mail, then listens for more.
    /// </summary>
    internal static async Task CatchUpAsync(bool checksMail, CancellationToken cancellationToken)
    {
        if (Shell is not { } shell || _startShell is not { } start)
        {
            return;
        }

        (_services?.GetService<INetworkMonitor>() as AndroidNetworkMonitor)?.Look();
        if (!shell.IsStarting)
        {
            // On screen, Shirmail checks the mail by itself.
            await Dispatcher.UIThread.InvokeAsync(() => shell.CatchUpAsync(checksMail && !shell.IsWindowActive, cancellationToken));
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (MainActivity.Current is not null)
            {
                // Its screen is starting it.
                return;
            }

            shell.IsWindowActive = false;
            await start();
            await shell.CatchUpAsync(checksMail && !shell.IsWindowActive, cancellationToken);
        }).WaitAsync(cancellationToken);
    }

    /// <summary>How long the phone may sleep before Shirmail has something to do, at most <paramref name="atMost"/>.</summary>
    internal static Task<TimeSpan> UntilNextDueAsync(TimeSpan atMost, CancellationToken cancellationToken) =>
        Shell is { IsStarting: false } shell ? Task.Run(() => shell.UntilNextDueAsync(atMost, cancellationToken), cancellationToken) : Task.FromResult(atMost);

    /// <summary>How long a notification pressed waits for Shirmail to be ready before giving up opening its message.</summary>
    private static readonly TimeSpan OpenWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A notification was pressed: once the window is up and its accounts are read, what the notification names
    /// (<paramref name="route"/>) opens: the message, where it is now, or the inbox for several messages.
    /// </summary>
    internal static void OpenRouteWhenReady(string route) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            var until = DateTime.UtcNow + OpenWait;
            while (Shell is not { IsStarting: false } && DateTime.UtcNow < until)
            {
                await Task.Delay(200);
            }

            if (Shell is { IsStarting: false } shell)
            {
                await shell.OpenRouteAsync(route);
            }
        });

    /// <summary>When this package was installed or last updated (milliseconds), 0 when Android does not say.</summary>
    private static long InstallTime(Context context)
    {
        try
        {
            return context.PackageManager?.GetPackageInfo(context.PackageName!, 0)?.LastUpdateTime ?? 0;
        }
        catch (global::Android.Content.PM.PackageManager.NameNotFoundException)
        {
            return 0;
        }
    }

    /// <summary>
    /// A permission was given or taken back: the contacts are read or forgotten; the watch of the mail starts again, its
    /// notification shown and its next check planned as the phone now allows. What is on screen follows by itself.
    /// </summary>
    private static void Apply(DevicePermission permission, AndroidContacts contacts, Context context)
    {
        switch (permission)
        {
            case DevicePermission.Contacts:
                contacts.OnPermissionChanged();
                break;
            case DevicePermission.Notifications or DevicePermission.Background or DevicePermission.ExactAlarms:
                MailWatchService.Start(context);
                break;
        }
    }

    public static DesktopStartup CreateStartup(Context context)
    {
        var filesDirectory = context.FilesDir!.AbsolutePath;
        var paths = new AppDataPaths(Path.Combine(filesDirectory, "Shirmail"));
        // Each installed build (not only each version number) brings its own files: a build that changes only
        // texts or pages keeps the same code, so the time the package was installed counts too.
        var version = $"{typeof(AndroidComposition).Assembly.ManifestModule.ModuleVersionId}-{InstallTime(context)}";
        var bundle = BundleFiles.Extract(context.Assets!, Path.Combine(filesDirectory, "bundle"), version);
        // The editor and the reader write in the application's font, not the one chosen for the phone.
        WebFonts.WriteTo(bundle);

        var application = context.ApplicationContext ?? context;
        var services = new ServiceCollection();
        // Sign-in of Google and Microsoft in a browser tab over the application.
        services.AddSingleton<IBrowserLauncher>(new CustomTabBrowser(application, () => MainActivity.Current));
        // Android has no resolv.conf: the name servers come from the network in use.
        services.AddSingleton(new DnsResolver(AndroidNameServers.For(application)));
        // A new version is installed by Android's own installer (registered before the defaults).
        services.AddSingleton<Shirmail.Application.Updates.IUpdateTarget>(new AndroidUpdateTarget(application, Path.Combine(paths.Root, "updates"), () => MainActivity.Current));
        // The names saved in the phone (registered before the defaults), and what the phone allows.
        var contacts = new AndroidContacts(application);
        var permissions = new AndroidPermissions(application, () => MainActivity.Current);
        permissions.Changed += (_, permission) => Apply(permission, contacts, application);
        services.AddSingleton<IDeviceContacts>(contacts);
        services.AddSingleton<IDevicePermissions>(permissions);
        Permissions = permissions;
        // Out of sight until its screen shows: Android may be starting Shirmail only to read the mail.
        var pace = new MailPace { IsInSight = false };
        Pace = pace;
        services.AddSingleton(pace);
        // Screen off, the phone is kept awake for as long as a message is being fetched.
        services.AddSingleton<IDeviceAwake>(new AndroidAwake(application));
        services.AddShirmailCore(paths, bundle);
        services.AddLogging(logging => logging.AddProvider(new LogcatLoggerProvider()));
        services.AddSingleton<ISecretVault>(new AndroidKeystoreVault(Path.Combine(paths.Root, "secrets")));
        services.AddSingleton<IFileDialogs>(new AndroidFileDialogs(new AvaloniaFileDialogs(), application, () => MainActivity.Current));
        services.AddSingleton<IDesktopNotifier>(new AndroidNotifier(context.ApplicationContext ?? context, () => Localizer.Current?["phone.notifications.channel"] ?? "Mail"));
        services.AddSingleton<INetworkMonitor>(new AndroidNetworkMonitor(application, pace));
        services.AddSingleton(StartupRegistration.CreateForCurrentPlatform());
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        // Messages and the formatted editor in the system web view of Android, as on the desktop.
        AndroidWebViewBackend.Register(() => MainActivity.Current ?? application);
        var htmlEditor = new HtmlEditorSupport(
            true,
            Path.Combine(bundle, "editor", "editor.html"),
            Path.Combine(paths.Root, "WebView"),
            Path.Combine(bundle, "reader", "reader.html"))
        {
            ShowsPdf = false,
        };

        var startup = ShirmailComposition.CreateStartup(_services, htmlEditor) with
        {
            CreateSingleView = shell => new PhoneShellView { DataContext = shell },
            ShellCreated = (shell, start) => (Shell, _startShell) = (shell, start),
        };
        startup.Localizer.DeviceVariant = "phone";
        startup.Localizer.HidesKeyboardShortcuts = true;
        Shirmail.Desktop.Services.DeviceTraits.IsPhone = true;
        Startup = startup;
        // The mail is checked in the background too, about every quarter of an hour.
        MailCheckJob.Schedule(application);
        AndroidScreen.Follow(application, pace);
        pace.Changed += (_, _) => MailWatchService.PlanAgain(application);
        MailWatchService.EnsureStarted(application);
        return startup;
    }
}

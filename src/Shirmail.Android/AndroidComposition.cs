// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content;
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

    /// <summary>The shell, once Avalonia has built it; it starts working only when its view is shown.</summary>
    internal static ShellViewModel? Shell { get; private set; }

    /// <summary>The permissions of the phone, read again each time Shirmail comes back on screen.</summary>
    internal static AndroidPermissions? Permissions { get; private set; }

    /// <summary>A check of the mail with no window, for a background wake-up that found none.</summary>
    internal static BackgroundMailCheck? CreateBackgroundCheck() =>
        _services is { } services && Startup is { } startup
            ? new BackgroundMailCheck(
                services.GetRequiredService<AccountQueries>(),
                services.GetRequiredService<MailQueries>(),
                services.GetRequiredService<OutboxProcessor>(),
                services.GetRequiredService<SynchronizeAndSort>(),
                startup.Preferences,
                startup.Localizer,
                services.GetRequiredService<IDesktopNotifier>(),
                services.GetRequiredService<ILogger<BackgroundMailCheck>>(),
                services.GetRequiredService<ContactNames>())
            : null;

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
        services.AddShirmailCore(paths, bundle);
        services.AddSingleton<ISecretVault>(new AndroidKeystoreVault(Path.Combine(paths.Root, "secrets")));
        services.AddSingleton<IFileDialogs>(new AndroidFileDialogs(new AvaloniaFileDialogs(), application, () => MainActivity.Current));
        services.AddSingleton<IDesktopNotifier>(new AndroidNotifier(context.ApplicationContext ?? context, () => Localizer.Current?["phone.notifications.channel"] ?? "Mail"));
        services.AddSingleton<INetworkMonitor, SystemNetworkMonitor>();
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
            ShellCreated = shell => Shell = shell,
        };
        startup.Localizer.DeviceVariant = "phone";
        startup.Localizer.HidesKeyboardShortcuts = true;
        Shirmail.Desktop.Services.DeviceTraits.IsPhone = true;
        Startup = startup;
        // The mail is checked in the background too, about every quarter of an hour.
        MailCheckJob.Schedule(application);
        return startup;
    }
}

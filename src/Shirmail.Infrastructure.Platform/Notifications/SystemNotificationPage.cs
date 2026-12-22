// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics;

namespace Shirmail.Infrastructure.Platform.Notifications;

/// <summary>
/// The page of the system's settings about notifications: a fixed address or tool of the system, never a text that
/// comes from a message or from the user.
/// </summary>
internal sealed record SystemNotificationPage(string Program, IReadOnlyList<string> Arguments, bool IsAddress = false)
{
    public static SystemNotificationPage Windows { get; } = new("ms-settings:notifications", [], IsAddress: true);

    public static SystemNotificationPage MacOS { get; } = new("open", ["x-apple.systempreferences:com.apple.preference.notifications"]);

    /// <summary>
    /// The page of the desktop named by XDG_CURRENT_DESKTOP ("ubuntu:GNOME", "KDE"…), when its settings tool is
    /// installed; null elsewhere: each desktop has its own tool and there is no common address.
    /// </summary>
    public static SystemNotificationPage? ForLinux(string? desktop, Func<string, bool> isInstalled)
    {
        ArgumentNullException.ThrowIfNull(isInstalled);
        foreach (var name in (desktop ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            SystemNotificationPage? page = name.ToUpperInvariant() switch
            {
                "GNOME" or "UNITY" => new("gnome-control-center", ["notifications"]),
                // Plasma 6, then Plasma 5.
                "KDE" => new(isInstalled("systemsettings") ? "systemsettings" : "systemsettings5", ["kcm_notifications"]),
                "X-CINNAMON" or "CINNAMON" => new("cinnamon-settings", ["notifications"]),
                "XFCE" => new("xfce4-notifyd-config", []),
                _ => null,
            };
            if (page is not null && isInstalled(page.Program))
            {
                return page;
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="tool"/> is in one of the folders of PATH.</summary>
    public static bool IsInstalled(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(folder => File.Exists(Path.Combine(folder, tool)));

    public bool TryOpen()
    {
        var start = new ProcessStartInfo(Program) { UseShellExecute = IsAddress };
        foreach (var argument in Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            // An address is handed to the system, which may give no process back.
            using var process = Process.Start(start);
            return IsAddress || process is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}

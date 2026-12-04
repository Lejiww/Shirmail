// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;
using Shirmail.Application.Preferences;

namespace Shirmail.Infrastructure.Platform;

/// <summary>Selects how Shirmail is launched with the user's session on the current OS.</summary>
public static class StartupRegistration
{
    /// <summary>
    /// Argument of a launch made by the system when the session opens: Shirmail then starts behind its
    /// notification-area icon, and leaves an already running Shirmail alone.
    /// </summary>
    public const string BackgroundArgument = "--background";

    public static IStartupRegistration CreateForCurrentPlatform() =>
        OperatingSystem.IsWindows() ? new WindowsStartupRegistration(Environment.ProcessPath) : new NoStartupRegistration();
}

/// <summary>macOS and Linux: not offered.</summary>
internal sealed class NoStartupRegistration : IStartupRegistration
{
    public bool IsSupported => false;

    public bool IsEnabled => false;

    public bool TrySetEnabled(bool enabled) => false;
}

/// <summary>
/// Windows: a value of the user's <c>Run</c> key, which needs no administrator rights. The list of startup
/// applications of Windows (Settings, Task Manager) switches an entry off without removing it, in a second
/// key: an entry switched off there counts as disabled, and enabling from Shirmail switches it back on.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsStartupRegistration(string? executable, string root = @"Software\Microsoft\Windows\CurrentVersion") : IStartupRegistration
{
    internal const string ValueName = "Shirmail";

    private readonly string _runKey = root + @"\Run";
    private readonly string _approvedKey = root + @"\Explorer\StartupApproved\Run";

    /// <summary>Not when run through the dotnet host: its path alone would launch nothing.</summary>
    public bool IsSupported =>
        !string.IsNullOrEmpty(executable) && !Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase);

    public bool IsEnabled
    {
        get
        {
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(_runKey);
                if (run?.GetValue(ValueName) is not string { Length: > 0 })
                {
                    return false;
                }

                // The first byte of the system's own switch is odd when the entry is off.
                using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey);
                return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    /// <summary>The command Windows runs: the path quoted (it may hold spaces), then the background argument.</summary>
    internal string Command => $"\"{executable}\" {StartupRegistration.BackgroundArgument}";

    public bool TrySetEnabled(bool enabled)
    {
        if (!IsSupported)
        {
            return false;
        }

        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(_runKey);
            if (enabled)
            {
                run.SetValue(ValueName, Command, RegistryValueKind.String);
            }
            else
            {
                run.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey, writable: true);
            approved?.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}

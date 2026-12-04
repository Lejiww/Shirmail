// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics;

namespace Shirmail.Infrastructure.Platform.OAuth;

/// <summary>Opens a web page; replaced in tests by a simulated user.</summary>
internal interface IBrowserLauncher
{
    /// <summary>Returns false when no browser could be started.</summary>
    bool Open(Uri uri);
}

/// <summary>
/// The user's default browser, where sign-in happens (RFC 8252 forbids embedded web views, which
/// would let the application read the password).
/// </summary>
internal sealed class SystemBrowser : IBrowserLauncher
{
    public bool Open(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }
            : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false, ArgumentList = { uri.AbsoluteUri } };
        try
        {
            using var process = Process.Start(start);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics;

namespace Shirmail.Infrastructure.Platform.OAuth;

/// <summary>
/// Opens the sign-in page of a provider in a browser of the system: the default browser on a computer,
/// a browser tab over the application on a phone. Replaced in tests by a simulated user.
/// </summary>
public interface IBrowserLauncher
{
    /// <summary>Returns false when no browser could be started.</summary>
    bool Open(Uri uri);

    /// <summary>
    /// Where the browser goes once the provider has sent it back (an address that opens the application
    /// on a phone), or null to show a page that says the sign-in is over.
    /// </summary>
    string? ReturnAddress => null;

    /// <summary>
    /// The provider sent the browser back to the application (signed in or refused): a phone brings the
    /// application back over its browser tab. Nothing to do on a computer.
    /// </summary>
    void SignInEnded()
    {
    }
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

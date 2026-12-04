// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Win32;

namespace Shirmail.App;

/// <summary>
/// On Windows, the window buttons carry system roles (the maximize button keeps its snap layouts menu): the
/// system answers for them and shows the arrow. This hook shows the hand over all of their surface instead,
/// as over every other clickable element of the application. Installed once, for every window that opens.
/// </summary>
internal static partial class CaptionCursor
{
    internal const uint SetCursorMessage = 0x0020;
    internal const int MinimizeHit = 8;
    internal const int MaximizeHit = 9;
    internal const int CloseHit = 20;
    private const int HandCursor = 32649;

    public static void Install()
    {
        if (OperatingSystem.IsWindows())
        {
            Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Win32Properties.AddWndProcHookCallback(window, Hook), RoutingStrategies.Direct);
        }
    }

    /// <summary>Whether a WM_SETCURSOR for this hit-test code concerns one of the window buttons.</summary>
    internal static bool IsCaptionButton(nint lParam) => (int)(lParam & 0xFFFF) is MinimizeHit or MaximizeHit or CloseHit;

    private static nint Hook(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != SetCursorMessage || !IsCaptionButton(lParam))
        {
            return 0;
        }

        var cursor = LoadCursor(0, HandCursor);
        if (cursor == 0)
        {
            return 0;
        }

        SetCursor(cursor);
        handled = true;
        return 1;
    }

    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LoadCursor(nint instance, nint name);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SetCursor(nint cursor);
}

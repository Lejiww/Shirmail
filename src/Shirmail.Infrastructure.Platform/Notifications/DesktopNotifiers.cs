// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Shirmail.Application.Preferences;

namespace Shirmail.Infrastructure.Platform.Notifications;

/// <summary>Selects the native notification mechanism of the current OS.</summary>
public static class DesktopNotifierFactory
{
    public static IDesktopNotifier CreateForCurrentPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsTrayNotifier();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new ProcessNotifier("osascript", (title, body) =>
                ["-e", "on run argv", "-e", "display notification (item 2 of argv) with title (item 1 of argv)", "-e", "end run", title, body],
                SystemNotificationPage.MacOS);
        }

        return new ProcessNotifier("notify-send", (title, body) => ["--app-name=Shirmail", "--", title, body],
            SystemNotificationPage.ForLinux(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"), SystemNotificationPage.IsInstalled));
    }
}

/// <summary>
/// Linux (libnotify notify-send) and macOS (osascript): text passed as arguments, never through a shell. Their
/// output is not redirected: nothing reads it, and a full pipe would hold the tool.
/// </summary>
internal sealed class ProcessNotifier(string tool, Func<string, string, IReadOnlyList<string>> arguments, SystemNotificationPage? settings = null) : IDesktopNotifier
{
    public bool HasSystemSettings => settings is not null;

    // These systems set Shirmail's notifications as a whole: there is no page for one account.
    public bool OpenSystemSettings(NotificationSource? source) => settings?.TryOpen() ?? false;

    // notify-send and osascript give nothing back when the notification is pressed: clicked is not called.
    public void Show(string title, string body, Action? clicked = null)
    {
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments(Clean(title), Clean(body)))
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start);
        }
        catch (Win32Exception)
        {
            // Tool not installed: notifications are optional.
        }
    }

    private static string Clean(string text) => new([.. (text ?? string.Empty).Where(c => !char.IsControl(c) || c == '\n').Take(240)]);
}

/// <summary>
/// Windows: the application's notification-area icon, which also carries the notifications (balloons,
/// shown by Windows 10/11 as toasts). A click asks for the main window, a right click for the menu.
/// Pure Win32 (shell32/user32), no package and no registration required. The icon belongs to a hidden
/// top-level window, which hears the <c>TaskbarCreated</c> broadcast of a restarted Explorer and adds the
/// icon back (a message-only window never receives broadcasts).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsTrayNotifier : IDesktopNotifier, ISystemTray, IDisposable
{
    private const int LeftButtonUp = 0x0202; // WM_LBUTTONUP
    private const int RightButtonUp = 0x0205; // WM_RBUTTONUP
    private const int ContextMenu = 0x007B; // WM_CONTEXTMENU
    private const uint NimAdd = 0;
    private const uint NimModify = 1;
    private const uint NimDelete = 2;
    private const uint NifMessage = 0x1;
    private const uint NifIcon = 0x2;
    private const uint CallbackMessage = 0x8000 + 1; // WM_APP + 1
    private const int BalloonUserClick = 0x0400 + 5; // NIN_BALLOONUSERCLICK
    private const int WindowProcIndex = -4; // GWLP_WNDPROC
    private const uint NifTip = 0x4;
    private const uint NifInfo = 0x10;
    private const uint NiifInfo = 0x1;
    private const uint NiifRespectQuietTime = 0x80;
    private const uint ToolWindowStyle = 0x80; // WS_EX_TOOLWINDOW: never on the taskbar nor in Alt+Tab
    private const uint AllowMessage = 1; // MSGFLT_ALLOW

    private IntPtr _window;
    private IntPtr _icon;
    private bool _ownsIcon; // extracted from the executable: destroyed with the notifier (a system icon is shared)
    private bool _added;
    private IntPtr _previousProc;
    private WindowProc? _proc; // kept alive: Windows calls it
    private Action? _clicked;
    private string _tooltip = "Shirmail";
    private uint _taskbarCreated; // registered message broadcast by Explorer when the taskbar is created again

    /// <summary>How many times the window heard that the taskbar was created again.</summary>
    internal int TaskbarRecreations { get; private set; }

    /// <summary>Whether the notification area holds the icon (as far as this process knows).</summary>
    internal bool IconAdded => _added;

    /// <summary>The hidden window that owns the icon (zero before the first use).</summary>
    internal IntPtr Window => _window;

    public event EventHandler? Activated;

    public event EventHandler<TrayMenuRequestedEventArgs>? MenuRequested;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    public bool HasSystemSettings => true;

    // Windows sets Shirmail's notifications as a whole: there is no page for one account.
    public bool OpenSystemSettings(NotificationSource? source) => SystemNotificationPage.Windows.TryOpen();

    /// <summary>The notification pressed: Windows tells the icon's window, on the thread that made it (the UI thread).</summary>
    public void Show(string title, string body, Action? clicked = null)
    {
        _clicked = clicked;
        try
        {
            EnsureWindow();
            if (_window == IntPtr.Zero)
            {
                return;
            }

            var data = NotifyIconData.Create(_window, _icon, _tooltip, title, body);
            data.uFlags = NifMessage | NifIcon | NifTip | NifInfo;
            data.uCallbackMessage = CallbackMessage;
            data.dwInfoFlags = NiifInfo | NiifRespectQuietTime;
            _added = ShellNotifyIcon(_added ? NimModify : NimAdd, ref data) || _added;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException)
        {
            // Notification area unavailable (server core, kiosk): ignore.
        }
    }

    public void ShowIcon(string tooltip)
    {
        _tooltip = string.IsNullOrWhiteSpace(tooltip) ? "Shirmail" : tooltip;
        try
        {
            EnsureWindow();
            if (_window == IntPtr.Zero)
            {
                return;
            }

            var data = NotifyIconData.Create(_window, _icon, _tooltip, string.Empty, string.Empty);
            data.uFlags = NifMessage | NifIcon | NifTip;
            data.uCallbackMessage = CallbackMessage;
            _added = ShellNotifyIcon(_added ? NimModify : NimAdd, ref data) || _added;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException)
        {
            // Notification area unavailable (server core, kiosk): the window simply closes as before.
        }
    }

    public void HideIcon()
    {
        if (!_added)
        {
            return;
        }

        var data = NotifyIconData.Create(_window, _icon, string.Empty, string.Empty, string.Empty);
        ShellNotifyIcon(NimDelete, ref data);
        _added = false;
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = NotifyIconData.Create(_window, _icon, string.Empty, string.Empty, string.Empty);
            ShellNotifyIcon(NimDelete, ref data);
            _added = false;
        }

        if (_window != IntPtr.Zero)
        {
            DestroyWindow(_window);
            _window = IntPtr.Zero;
        }

        if (_ownsIcon && _icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
        }

        _icon = IntPtr.Zero;
        _ownsIcon = false;
    }

    internal void EnsureWindow()
    {
        if (_window != IntPtr.Zero)
        {
            return;
        }

        // A top-level window that is never shown: unlike a message-only window, it receives broadcasts.
        var module = GetModuleHandle(null);
        _window = CreateWindowEx(ToolWindowStyle, "STATIC", "ShirmailNotifications", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
        if (_window != IntPtr.Zero)
        {
            _proc = OnMessage;
            _previousProc = SetWindowLongPtr(_window, WindowProcIndex, Marshal.GetFunctionPointerForDelegate(_proc));
            _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

            // An elevated process would otherwise not hear it from the (unelevated) Explorer.
            if (_taskbarCreated != 0)
            {
                ChangeWindowMessageFilterEx(_window, _taskbarCreated, AllowMessage, IntPtr.Zero);
            }
        }

        if (_icon != IntPtr.Zero)
        {
            return;
        }

        var exe = Environment.ProcessPath;
        _icon = exe is null ? IntPtr.Zero : ExtractIcon(module, exe, 0);
        _ownsIcon = _icon != IntPtr.Zero && _icon != new IntPtr(1);
        if (!_ownsIcon)
        {
            _icon = LoadIcon(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION
        }
    }

    /// <summary>
    /// Explorer restarted: its notification area forgot every icon. The icon, if it was shown, is added back
    /// with its tooltip (a pending balloon is not shown again).
    /// </summary>
    private void RestoreIcon()
    {
        TaskbarRecreations++;
        if (!_added)
        {
            return;
        }

        var data = NotifyIconData.Create(_window, _icon, _tooltip, string.Empty, string.Empty);
        data.uFlags = NifMessage | NifIcon | NifTip;
        data.uCallbackMessage = CallbackMessage;

        // The icon may still be there (the message was sent for another reason): it is then updated instead.
        _added = ShellNotifyIcon(NimAdd, ref data) || ShellNotifyIcon(NimModify, ref data);
    }

    private IntPtr OnMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == _taskbarCreated && _taskbarCreated != 0)
        {
            RestoreIcon();
            return IntPtr.Zero;
        }

        if (message == CallbackMessage)
        {
            switch ((int)(lParam.ToInt64() & 0xFFFF))
            {
                case BalloonUserClick when _clicked is { } clicked:
                    _clicked = null;
                    clicked();
                    return IntPtr.Zero;
                case LeftButtonUp:
                    Activated?.Invoke(this, EventArgs.Empty);
                    return IntPtr.Zero;
                case RightButtonUp or ContextMenu:
                    var point = GetCursorPos(out var cursor) ? cursor : default;
                    MenuRequested?.Invoke(this, new TrayMenuRequestedEventArgs(point.X, point.Y));
                    return IntPtr.Zero;
            }
        }

        return CallWindowProc(_previousProc, window, message, wParam, lParam);
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out CursorPoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [LibraryImport("user32.dll", EntryPoint = "CallWindowProcW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr CallWindowProc(IntPtr previous, IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint RegisterWindowMessage(string name);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeWindowMessageFilterEx(IntPtr window, uint message, uint action, IntPtr changeFilter);

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShellNotifyIcon(uint message, ref NotifyIconData data);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(IntPtr window);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr icon);

    [LibraryImport("user32.dll", EntryPoint = "LoadIconW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr ExtractIcon(IntPtr instance, string path, uint index);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr GetModuleHandle(string? name);

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        public fixed char szTip[128];
        public uint dwState;
        public uint dwStateMask;
        public fixed char szInfo[256];
        public uint uVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;

        public static NotifyIconData Create(IntPtr window, IntPtr icon, string tip, string title, string body)
        {
            var data = new NotifyIconData { cbSize = (uint)sizeof(NotifyIconData), hWnd = window, uID = 1, hIcon = icon };
            Copy(tip, data.szTip, 128);
            Copy(title, data.szInfoTitle, 64);
            Copy(body, data.szInfo, 256);
            return data;
        }

        private static void Copy(string value, char* destination, int capacity)
        {
            var text = (value ?? string.Empty).AsSpan();
            var length = Math.Min(text.Length, capacity - 1);
            for (var i = 0; i < length; i++)
            {
                destination[i] = text[i];
            }

            destination[length] = '\0';
        }
    }
}

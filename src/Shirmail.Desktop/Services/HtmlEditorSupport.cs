// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.Services;

/// <summary>
/// Whether this computer can run the system web view, which hosts the formatted (HTML) message editor
/// and shows received HTML messages, and where their pages and their private
/// web profile live. Decided once at startup; when the web view fails later, the editor falls back to
/// plain text and the reader to the built-in HTML renderer for that message.
/// </summary>
public sealed class HtmlEditorSupport
{
    public HtmlEditorSupport(bool isAvailable, string? editorPage, string? profileDirectory, string? readerPage = null)
    {
        IsAvailable = isAvailable && editorPage is not null && profileDirectory is not null;
        EditorPage = editorPage;
        ProfileDirectory = profileDirectory;
        ReaderPage = isAvailable && profileDirectory is not null ? readerPage : null;
    }

    public static HtmlEditorSupport Unavailable { get; } = new(false, null, null);

    public bool IsAvailable { get; }

    /// <summary>Full path of <c>editor/editor.html</c> next to the application.</summary>
    public string? EditorPage { get; }

    /// <summary>Full path of <c>reader/reader.html</c> next to the application; null: messages use the built-in renderer.</summary>
    public string? ReaderPage { get; }

    /// <summary>
    /// The web view shows a PDF by itself (WebView2, WKWebView). Android's and WebKitGTK's have no PDF viewer: they
    /// would only offer to save it, so a PDF attachment opens in the system's application there.
    /// </summary>
    public bool ShowsPdf { get; init; } = true;

    /// <summary>Private folder of the web view (cache, settings); never shared with a browser profile.</summary>
    public string? ProfileDirectory { get; }

    /// <summary>
    /// Chromium options of every web view of the application. They share one profile, which requires
    /// the same options for all. Window occlusion tracking is off: with it, a web view hidden while the
    /// next message loads (or under a dialog) sometimes stayed blank once shown again, because the
    /// engine still took it for covered and stopped painting it.
    /// </summary>
    public const string BrowserArguments = "--disable-features=CalculateNativeWinOcclusion";

    /// <summary>Puts a web view in the private profile, with the options shared by all.</summary>
    public static void Configure(NativeWebView.Controls.NativeWebView web, string profile)
    {
        ArgumentNullException.ThrowIfNull(web);
        web.InstanceConfiguration.EnvironmentOptions.UserDataFolder = profile;
        web.InstanceConfiguration.EnvironmentOptions.AdditionalBrowserArguments = BrowserArguments;
    }

    /// <summary>
    /// Tells the engine of a Windows web view whether it is shown. Hiding the control only hides its host
    /// window: the engine keeps its own visibility, and its window was seen hidden while its host showed,
    /// leaving a black area for the rest of the session. Shown, the engine is made visible, and when its
    /// window is still hidden it is hidden then shown again, which brings its window back. The Windows
    /// backend hands its engine controller out as a COM handle of the managed <c>CoreWebView2Controller</c>,
    /// whose <c>IsVisible</c> is set through that object. Elsewhere there is nothing to tell. False: the engine is not
    /// ready to be told. Only <see cref="WebViewEngine"/> calls this, so that no web view is forgotten hidden.
    /// </summary>
    internal static bool SetEngineVisible(NativeWebView.Controls.NativeWebView web, bool visible)
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            if (!web.TryGetControllerHandle(out var handle) || handle.Handle == 0 || handle.Handle == PlaceholderController
                || !string.Equals(handle.HandleDescriptor, "ICoreWebView2Controller", StringComparison.Ordinal)
                || System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(handle.Handle) is not { } controller
                || controller.GetType().GetProperty("IsVisible") is not { CanWrite: true } property || property.PropertyType != typeof(bool))
            {
                return false;
            }

            if (visible && IsEngineWindowHidden(web))
            {
                property.SetValue(controller, false);
            }

            property.SetValue(controller, visible);
            return true;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or ArgumentException
            or System.Reflection.TargetInvocationException or System.Runtime.InteropServices.COMException)
        {
            // The web view is closing: there is nothing left to show.
            return false;
        }
    }

    /// <summary>The engine's own window, inside the web view's host window, lacks its visible style.</summary>
    private static bool IsEngineWindowHidden(NativeWebView.Controls.NativeWebView web)
    {
        if (!web.TryGetPlatformHandle(out var host) || host.Handle == 0 || host.Handle == PlaceholderWindow
            || !string.Equals(host.HandleDescriptor, "HWND", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var engine = NativeMethods.FindWindowEx(host.Handle, 0, "Chrome_WidgetWin_0", null);
        return engine != 0 && (NativeMethods.GetWindowLongPtr(engine, NativeMethods.WindowStyle) & NativeMethods.Visible) == 0;
    }

    /// <summary>Values the Windows backend gives before its window and its engine exist; not real handles.</summary>
    private const nint PlaceholderWindow = 4097;
    private const nint PlaceholderController = 4099;

    private static class NativeMethods
    {
        public const int WindowStyle = -16;
        public const long Visible = 0x10000000;

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "FindWindowExW")]
        public static extern nint FindWindowEx(nint parent, nint after, string? className, string? title);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern nint GetWindowLongPtr64(nint window, int index);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong32(nint window, int index);

        public static long GetWindowLongPtr(nint window, int index) =>
            IntPtr.Size == 8 ? GetWindowLongPtr64(window, index) : GetWindowLong32(window, index);
    }
}

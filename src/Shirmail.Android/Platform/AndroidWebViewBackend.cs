// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using System.Text.Json;
using Android.Content;
using Android.Runtime;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using Avalonia.Threading;
using Java.Interop;
using NativeWebView.Core;
using NativeWebView.Interop;
using AWebView = Android.Webkit.WebView;

namespace Shirmail.Android.Platform;

/// <summary>
/// The system web view of Android behind the <c>NativeWebView</c> control used by the reader, the editor and
/// the preview of attachments. It offers what those pages use on the desktop: the bridge
/// <c>window.chrome.webview</c> (messages in both directions), scripts run by the application, the
/// interception of every resource and the cancellation of navigations. The page files of Shirmail are
/// served with a small bridge script added in their head; nothing else is changed.
/// </summary>
internal sealed class AndroidWebViewBackend : INativeWebViewBackend, INativeWebViewNativeControlAttachment, INativeWebViewInstanceConfigurationTarget
{
    /// <summary>Name of the bridge script, served next to the page that asks for it.</summary>
    private const string BridgeFile = "shirmail-host.js";

    private const string Bridge = """
        (function () {
          if (window.chrome && window.chrome.webview) { return; }
          var listeners = [];
          window.chrome = window.chrome || {};
          window.chrome.webview = {
            postMessage: function (message) {
              ShirmailHost.postMessage(typeof message === 'string' ? message : JSON.stringify(message));
            },
            addEventListener: function (type, listener) { if (type === 'message') { listeners.push(listener); } },
            removeEventListener: function (type, listener) {
              var index = listeners.indexOf(listener);
              if (index >= 0) { listeners.splice(index, 1); }
            }
          };
          window.__shirmailReceive = function (data) {
            var event = { data: data };
            listeners.slice().forEach(function (listener) {
              try { listener(event); } catch (error) { console.error(error); }
            });
          };
        })();
        """;

    private static readonly IWebViewPlatformFeatures SupportedFeatures = new WebViewPlatformFeatures(
        NativeWebViewPlatform.Android,
        NativeWebViewFeature.EmbeddedView | NativeWebViewFeature.WebResourceRequestInterception
        | NativeWebViewFeature.NewWindowRequestInterception | NativeWebViewFeature.ControllerOptions
        | NativeWebViewFeature.NativePlatformHandle | NativeWebViewFeature.ScriptExecution
        | NativeWebViewFeature.WebMessageChannel | NativeWebViewFeature.NavigationCancellation);

    private readonly Func<Context> _context;
    private AWebView? _web;
    private FrameLayout? _frame;
    private bool _javaScript = true;
    private bool _disposed;

    public AndroidWebViewBackend(Func<Context> context) => _context = context;

    /// <summary>The view of the application that holds the web views (Avalonia's view of the activity).</summary>
    private static WeakReference<ViewGroup>? _host;

    /// <summary>Makes the control of every web view use this backend on Android.</summary>
    public static void Register(Func<Context> context)
    {
        NativeWebViewRuntime.Factory.RegisterNativeWebViewBackend(
            NativeWebViewPlatform.Android, () => new AndroidWebViewBackend(context), SupportedFeatures);
        // Avalonia takes the system focus back at each touch. A touch on a web view leaves it there, so that the
        // keyboard types into the page; a touch anywhere else gives it back to the application.
        Avalonia.Input.InputElement.PointerPressedEvent.AddClassHandler<Avalonia.Controls.TopLevel>(
            (_, e) => KeepFocusIn(e.Source is Avalonia.Visual source
                && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<NativeWebView.Controls.NativeWebView>(source, includeSelf: true) is not null),
            Avalonia.Interactivity.RoutingStrategies.Tunnel,
            handledEventsToo: true);
    }

    private static void KeepFocusIn(bool webView)
    {
        if (_host?.TryGetTarget(out var host) == true)
        {
            host.DescendantFocusability = webView ? DescendantFocusability.AfterDescendants : DescendantFocusability.BeforeDescendants;
        }
    }

    public NativeWebViewPlatform Platform => NativeWebViewPlatform.Android;

    public IWebViewPlatformFeatures Features => SupportedFeatures;

    public Uri? CurrentUrl => _web?.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null;

    public bool IsInitialized => _web is not null;

    public bool CanGoBack => _web?.CanGoBack() ?? false;

    public bool CanGoForward => _web?.CanGoForward() ?? false;

    public bool IsDevToolsEnabled { get; set; }

    public bool IsContextMenuEnabled { get; set; } = true;

    public bool IsStatusBarEnabled { get; set; }

    public bool IsZoomControlEnabled { get; set; }

    public double ZoomFactor => 1;

    public string? HeaderString { get; private set; }

    public string? UserAgentString => _web?.Settings.UserAgentString;

    public event EventHandler<NativeWebViewNavigationStartedEventArgs>? NavigationStarted;

    public event EventHandler<NativeWebViewNavigationCompletedEventArgs>? NavigationCompleted;

    public event EventHandler<NativeWebViewMessageReceivedEventArgs>? WebMessageReceived;

    public event EventHandler<NativeWebViewNewWindowRequestedEventArgs>? NewWindowRequested;

    public event EventHandler<NativeWebViewResourceRequestedEventArgs>? WebResourceRequested;

    public event EventHandler<CoreWebViewInitializedEventArgs>? CoreWebView2Initialized;

    // Desktop windows only: never raised on a phone.
    public event EventHandler<NativeWebViewOpenDevToolsRequestedEventArgs>? OpenDevToolsRequested { add { } remove { } }

    public event EventHandler<NativeWebViewDestroyRequestedEventArgs>? DestroyRequested { add { } remove { } }

    public event EventHandler<NativeWebViewRequestCustomChromeEventArgs>? RequestCustomChrome { add { } remove { } }

    public event EventHandler<NativeWebViewRequestParentWindowPositionEventArgs>? RequestParentWindowPosition { add { } remove { } }

    public event EventHandler<NativeWebViewBeginMoveDragEventArgs>? BeginMoveDrag { add { } remove { } }

    public event EventHandler<NativeWebViewBeginResizeDragEventArgs>? BeginResizeDrag { add { } remove { } }

    public event EventHandler<NativeWebViewContextMenuRequestedEventArgs>? ContextMenuRequested { add { } remove { } }

    public event EventHandler<NativeWebViewNavigationHistoryChangedEventArgs>? NavigationHistoryChanged { add { } remove { } }

    public event EventHandler<CoreWebViewEnvironmentRequestedEventArgs>? CoreWebView2EnvironmentRequested { add { } remove { } }

    public event EventHandler<CoreWebViewControllerOptionsRequestedEventArgs>? CoreWebView2ControllerOptionsRequested { add { } remove { } }

    public void ApplyInstanceConfiguration(NativeWebViewInstanceConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _javaScript = configuration.ControllerOptions.IsJavaScriptEnabled;
        if (_web is { } web)
        {
            web.Settings.JavaScriptEnabled = _javaScript;
        }
    }

    public ValueTask InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_web is null)
        {
            _web = CreateWebView();
            CoreWebView2Initialized?.Invoke(this, new CoreWebViewInitializedEventArgs(true, null, _web));
        }

        return ValueTask.CompletedTask;
    }

    private AWebView CreateWebView()
    {
        var web = new AWebView(_context());
        var settings = web.Settings;
        settings.JavaScriptEnabled = _javaScript;
        // The pages of Shirmail and the attachments previewed are files of the application's private folder.
        settings.AllowFileAccess = true;
        settings.AllowContentAccess = false;
        settings.AllowFileAccessFromFileURLs = false;
        settings.AllowUniversalAccessFromFileURLs = false;
        settings.DomStorageEnabled = false;
        settings.SetGeolocationEnabled(false);
        settings.SetSupportMultipleWindows(true);
        settings.JavaScriptCanOpenWindowsAutomatically = false;
        settings.MediaPlaybackRequiresUserGesture = true;
        settings.MixedContentMode = MixedContentHandling.NeverAllow;
        settings.SaveFormData = false;
        // Pinching zooms a message or a preview; the editor keeps its scale (see Navigate). No zoom buttons.
        settings.SetSupportZoom(false);
        settings.BuiltInZoomControls = true;
        settings.DisplayZoomControls = false;
        // Opaque: a see-through web view over the surface of the application leaves a veil once removed.
        web.SetBackgroundColor(BackgroundColor());
        web.SetWebViewClient(new Client(this));
        web.SetWebChromeClient(new ChromeClient(this));
        web.AddJavascriptInterface(new HostBridge(this), "ShirmailHost");
        return web;
    }

    /// <summary>The page colour of the theme in use, shown until the page paints its own.</summary>
    private static global::Android.Graphics.Color BackgroundColor() =>
        Avalonia.Application.Current is { } app && app.TryGetResource("Brush.Surface.Card", app.ActualThemeVariant, out var value)
        && value is Avalonia.Media.ISolidColorBrush brush
            ? new global::Android.Graphics.Color(brush.Color.R, brush.Color.G, brush.Color.B)
            : global::Android.Graphics.Color.White;

    public NativePlatformHandle AttachToNativeParent(NativePlatformHandle parentHandle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _web ??= CreateWebView();
        DetachFromNativeParent();
        if (Java.Lang.Object.GetObject<ViewGroup>(parentHandle.Handle, JniHandleOwnership.DoNotTransfer) is { } host)
        {
            _host = new WeakReference<ViewGroup>(host);
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                // Android greys a focused view that draws no focused state of its own: here, the whole application.
                host.DefaultFocusHighlightEnabled = false;
            }
        }

        // A new frame for each attachment: the host releases it when it detaches, the web view stays.
        _frame = new TouchFrame(_web.Context!);
        _frame.AddView(_web, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        return new NativePlatformHandle(_frame.Handle, "android.view.View");
    }

    public void DetachFromNativeParent() => DetachFromNativeParent(true);

    public void DetachFromNativeParent(bool preserveRuntime)
    {
        if (_web?.Parent is ViewGroup parent)
        {
            if (_web.HasFocus)
            {
                // The page typed into goes away: the focus goes back to the application first.
                KeepFocusIn(false);
                _web.ClearFocus();
                if (_host?.TryGetTarget(out var host) == true)
                {
                    host.RequestFocus();
                }
            }

            parent.RemoveView(_web);
        }

        _frame = null;
    }

    public void Navigate(string url) => Navigate(new Uri(url, UriKind.Absolute));

    public void Navigate(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _web ??= CreateWebView();
        var started = new NativeWebViewNavigationStartedEventArgs(uri, false);
        NavigationStarted?.Invoke(this, started);
        if (!started.Cancel)
        {
            _web.Settings.SetSupportZoom(IsZoomable(uri));
            _web.LoadUrl(uri.AbsoluteUri);
        }
    }

    /// <summary>Every page but the editor, where a pinch would only get in the way of writing.</summary>
    internal static bool IsZoomable(Uri uri) =>
        !uri.AbsolutePath.EndsWith("/editor/editor.html", StringComparison.OrdinalIgnoreCase);

    public void Reload() => _web?.Reload();

    public void Stop() => _web?.StopLoading();

    public void GoBack() => _web?.GoBack();

    public void GoForward() => _web?.GoForward();

    public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (_web is not { } web)
        {
            throw new InvalidOperationException("The web view is not initialized.");
        }

        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => result.TrySetCanceled(cancellationToken));
        web.EvaluateJavascript(script, new ScriptResult(result));
        return result.Task;
    }

    public Task PostWebMessageAsStringAsync(string message, CancellationToken cancellationToken = default) =>
        ExecuteScriptAsync($"window.__shirmailReceive && window.__shirmailReceive({JsonSerializer.Serialize(message)})", cancellationToken);

    public Task PostWebMessageAsJsonAsync(string message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        // Checked here: only a valid JSON value is written into the script.
        using var document = JsonDocument.Parse(message);
        return ExecuteScriptAsync($"window.__shirmailReceive && window.__shirmailReceive({document.RootElement.GetRawText()})", cancellationToken);
    }

    public void OpenDevToolsWindow()
    {
    }

    public Task<NativeWebViewPrintResult> PrintAsync(NativeWebViewPrintSettings? settings = null, CancellationToken cancellationToken = default) =>
        throw new PlatformNotSupportedException("Printing is not offered on a phone.");

    public Task<bool> ShowPrintUiAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

    public void SetZoomFactor(double zoomFactor)
    {
    }

    public void SetUserAgent(string? userAgent)
    {
        if (_web is { } web && userAgent is not null)
        {
            web.Settings.UserAgentString = userAgent;
        }
    }

    public void SetHeader(string? header) => HeaderString = header;

    public bool TryGetCommandManager(out INativeWebViewCommandManager? commandManager)
    {
        commandManager = null;
        return false;
    }

    public bool TryGetCookieManager(out INativeWebViewCookieManager? cookieManager)
    {
        cookieManager = null;
        return false;
    }

    public bool TryGetDownloadManager(out INativeWebViewDownloadManager? downloadManager)
    {
        downloadManager = null;
        return false;
    }

    public void MoveFocus(NativeWebViewFocusMoveDirection direction) => _web?.RequestFocus();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachFromNativeParent();
        if (_web is { } web)
        {
            web.StopLoading();
            web.RemoveJavascriptInterface("ShirmailHost");
            web.Destroy();
            web.Dispose();
            _web = null;
        }
    }

    private void OnMessage(string message)
    {
        if (!_disposed)
        {
            WebMessageReceived?.Invoke(this, new NativeWebViewMessageReceivedEventArgs(message, JsonSerializer.Serialize(message)));
        }
    }

    /// <summary>Is the navigation allowed by the page's owner? Called before following a link or a redirect.</summary>
    private bool AllowsNavigation(Uri uri, bool redirected)
    {
        var started = new NativeWebViewNavigationStartedEventArgs(uri, redirected);
        NavigationStarted?.Invoke(this, started);
        return !started.Cancel;
    }

    private void OnPageFinished(string? url, bool success, string? error)
    {
        if (!_disposed && url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            NavigationCompleted?.Invoke(this, new NativeWebViewNavigationCompletedEventArgs(uri, success, null, error));
        }
    }

    /// <summary>
    /// Every resource the page asks for: the bridge script is served here; the page of Shirmail gets the bridge
    /// in its head; anything else goes to the owner's filter first (a refusal is answered here, never fetched).
    /// </summary>
    private WebResourceResponse? Intercept(IWebResourceRequest request)
    {
        if (_disposed || request.Url?.ToString() is not { } address || !Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.IsFile && Path.GetFileName(uri.LocalPath) == BridgeFile)
        {
            return Response("text/javascript", 200, Bridge);
        }

        var headers = request.RequestHeaders?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase)
                      ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var asked = new NativeWebViewResourceRequestedEventArgs(uri, request.Method ?? "GET", headers);
        // The owners of the view check the address against their own fields: on the UI thread, as on the desktop.
        Dispatcher.UIThread.Invoke(() => WebResourceRequested?.Invoke(this, asked));
        if (asked.Handled)
        {
            return Response(asked.ContentType ?? "text/plain", asked.StatusCode is >= 100 and < 600 ? asked.StatusCode : 403, asked.ResponseBody ?? string.Empty);
        }

        // A page of Shirmail (reader, editor): its file with the bridge loaded before its own scripts.
        if (request.IsForMainFrame && uri.IsFile && uri.LocalPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            && File.Exists(uri.LocalPath) && IsApplicationPage(uri.LocalPath))
        {
            var html = File.ReadAllText(uri.LocalPath);
            var head = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
            if (head >= 0)
            {
                html = html.Insert(head + "<head>".Length, $"<script src=\"{BridgeFile}\"></script>");
            }

            return Response("text/html", 200, html);
        }

        return null;
    }

    /// <summary>Only the pages shipped with Shirmail get the bridge (never an attachment opened in preview).</summary>
    private static bool IsApplicationPage(string path)
    {
        var name = Path.GetFileName(path);
        var folder = Path.GetFileName(Path.GetDirectoryName(path));
        return (name, folder) is ("reader.html", "reader") or ("editor.html", "editor");
    }

    private static WebResourceResponse Response(string contentType, int status, string body)
    {
        var mime = contentType.Split(';')[0].Trim();
        var reason = status is >= 200 and < 300 ? "OK" : "Blocked";
        return new WebResourceResponse(mime, "utf-8", status, reason, new Dictionary<string, string>(), new MemoryStream(Encoding.UTF8.GetBytes(body)));
    }

    /// <summary>
    /// The frame of a web view. A finger put on the page gives it the system focus at once, and the application
    /// leaves it there for the whole gesture: a page that loses the focus under the finger drops the text being
    /// selected (no highlight, no handles, no menu to copy or share).
    /// </summary>
    private sealed class TouchFrame : FrameLayout
    {
        public TouchFrame(Context context) : base(context)
        {
        }

        /// <summary>
        /// The same frame, met again after its first object was released (the page closes: the host lets go of the
        /// frame before the web view leaves it). Without it, closing the page stops half-way with an error.
        /// </summary>
        public TouchFrame(IntPtr handle, JniHandleOwnership transfer) : base(handle, transfer)
        {
        }

        public override bool DispatchTouchEvent(MotionEvent? e)
        {
            if (e?.ActionMasked == MotionEventActions.Down)
            {
                KeepFocusIn(true);
                if (GetChildAt(0) is { HasFocus: false } page)
                {
                    page.RequestFocus();
                }
            }

            return base.DispatchTouchEvent(e);
        }
    }

    private sealed class Client(AndroidWebViewBackend owner) : WebViewClient
    {
        public override bool ShouldOverrideUrlLoading(AWebView? view, IWebResourceRequest? request)
        {
            if (request?.Url?.ToString() is not { } address || !Uri.TryCreate(address, UriKind.Absolute, out var uri))
            {
                return true;
            }

            return !owner.AllowsNavigation(uri, request.IsRedirect);
        }

        public override WebResourceResponse? ShouldInterceptRequest(AWebView? view, IWebResourceRequest? request) =>
            request is null ? null : owner.Intercept(request);

        public override void OnPageFinished(AWebView? view, string? url) => owner.OnPageFinished(url, true, null);

        public override void OnReceivedError(AWebView? view, IWebResourceRequest? request, WebResourceError? error)
        {
            if (request?.IsForMainFrame == true)
            {
                owner.OnPageFinished(request.Url?.ToString(), false, error?.Description?.ToString());
            }
        }

        public override bool OnRenderProcessGone(AWebView? view, RenderProcessGoneDetail? detail)
        {
            // The page process died: the owner loads the page again (same signal as on the desktop).
            if (view is not null && owner._web == view)
            {
                owner.DetachFromNativeParent();
                owner._web = null;
                view.Destroy();
                owner.OnPageFinished(view.Url ?? "about:blank", false, "browser-process-failed");
            }

            return true;
        }
    }

    private sealed class ChromeClient(AndroidWebViewBackend owner) : WebChromeClient
    {
        /// <summary>A page asking for a new window: the owner decides; no window is ever opened.</summary>
        public override bool OnCreateWindow(AWebView? view, bool isDialog, bool isUserGesture, global::Android.OS.Message? resultMsg)
        {
            var target = view?.GetHitTestResult()?.Extra;
            if (target is not null && Uri.TryCreate(target, UriKind.Absolute, out var uri))
            {
                owner.NewWindowRequested?.Invoke(owner, new NativeWebViewNewWindowRequestedEventArgs(uri));
            }

            return false;
        }
    }

    /// <summary>The object the bridge script calls; its calls arrive on a thread of the web view.</summary>
    private sealed class HostBridge(AndroidWebViewBackend owner) : Java.Lang.Object
    {
        [JavascriptInterface]
        [Export("postMessage")]
        public void PostMessage(string? message)
        {
            if (message is not null)
            {
                Dispatcher.UIThread.Post(() => owner.OnMessage(message));
            }
        }
    }

    private sealed class ScriptResult(TaskCompletionSource<string?> result) : Java.Lang.Object, IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value) => result.TrySetResult(value?.ToString());
    }
}

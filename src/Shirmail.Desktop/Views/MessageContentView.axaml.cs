// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NativeWebView.Core;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using TheArtOfDev.HtmlRenderer.Avalonia;
using TheArtOfDev.HtmlRenderer.Core.Entities;

namespace Shirmail.Desktop.Views;

/// <summary>Which part of a message a <see cref="MessageContentView"/> shows.</summary>
public enum MessagePart
{
    /// <summary>Everything, in a pane that scrolls; HTML by the built-in renderer.</summary>
    All,

    /// <summary>States, privacy notices and attachments, above the body.</summary>
    Notices,

    /// <summary>The body alone, filling its area and scrolling by itself: HTML in the system web view.</summary>
    Body,
}

/// <summary>
/// View glue only. With the system web view, the body shows in a fixed area (Part Body),
/// because a native view is not clipped by a scrolling pane. Its page is locked down: only
/// <c>reader.html</c> and <c>reader.js</c> load, every other request and navigation is refused, no new
/// window, no developer tools, and the message's markup never runs; it is hidden while a dialog is
/// shown over it. Otherwise the built-in renderer shows the message (Part All), and it never fetches
/// anything either: images other than the message's own inline images (data URIs) are refused.
/// Either way, a clicked link goes to the view model, which shows the real address before the
/// system opens it.
/// </summary>
public sealed partial class MessageContentView : UserControl
{
    public static readonly StyledProperty<MessagePart> PartProperty =
        AvaloniaProperty.Register<MessageContentView, MessagePart>(nameof(Part));

    private ReadingViewModel? _reading;
    private ShellViewModel? _shell;
    private Window? _window;
    private NativeWebView.Controls.NativeWebView? _web;
    private string? _readerDirectory;
    private Uri? _readerPage;
    private bool _webReady;
    private bool _webStarting;

    // The page is told again what to show when the web view comes back on screen, and the
    // conversation is sent once per burst of changes.
    private bool _webWasShown;
    private bool _postScheduled;
    private string? _shownConversation;

    // Addresses found in the text of the message, for the text blocks shown without the web view.
    private IReadOnlyList<TextLink> _bodyLinks = [];

    // Attachment preview: a second web view, without scripts, that loads one file and nothing else.
    private NativeWebView.Controls.NativeWebView? _previewWeb;
    private Task? _previewStarting;
    private Uri? _previewAddress;

    public MessageContentView()
    {
        InitializeComponent();
        HtmlBody.LinkClicked += OnLinkClicked;
        HtmlBody.ImageLoad += OnImageLoad;
        foreach (var block in new[] { ReadingBody, FillReadingBody })
        {
            block.AddHandler(PointerReleasedEvent, OnBodyTextReleased, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            block.PointerMoved += OnBodyTextMoved;
        }

        if (DeviceTraits.IsPhone)
        {
            ArrangeForPhone();
        }

        ApplyPart();
    }

    /// <summary>
    /// A phone: one line says what privacy kept out of the message, and opens a page with the notices and their
    /// choices. The switch to plain text is in the menu of the reading page.
    /// </summary>
    private void ArrangeForPhone()
    {
        FormatToggle.IsVisible = false;
        MoveActionsUnder(ImagesNoticeRow, LoadImagesButton);
        MoveActionsUnder(TrackerNoticeRow, LoadTrackersButton, KeepTrackersBlockedButton);
        // "Always load" keeps lines of its own, under the one "Load images" now takes: its text wraps.
        ImagesNoticeRow.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Grid.SetRow(TrustImagesButton, 2);
        TrustImagesButton.Bind(MinHeightProperty, TrustImagesButton.GetResourceObservable("Size.IconButton"));
        TrustImagesButton.Height = double.NaN;
        PrivacyRow.Bind(IsVisibleProperty, new Binding(nameof(ReadingViewModel.HasPrivacyNotice)));
        foreach (var notice in new Control[] { ImagesNoticeRow, TrackerNotice })
        {
            ((Panel)notice.Parent!).Children.Remove(notice);
            PrivacyPage.Children.Add(notice);
        }

        // A choice made, the page closes on the message, which shows the result (or the question asked first).
        foreach (var choice in new[] { LoadImagesButton, TrustImagesButton, LoadTrackersButton, KeepTrackersBlockedButton })
        {
            choice.Click += (_, _) => PrivacyRow.Flyout?.Hide();
        }
    }

    /// <summary>On a narrow screen the text of a notice keeps the whole width; its actions go on a line below.</summary>
    private static void MoveActionsUnder(Grid row, params Button[] actions)
    {
        var line = new WrapPanel { ItemSpacing = 4, LineSpacing = 2, Margin = new Thickness(-6, 2, 0, 0) };
        Grid.SetRow(line, 1);
        Grid.SetColumn(line, 1);
        Grid.SetColumnSpan(line, 3);
        foreach (var action in actions)
        {
            row.Children.Remove(action);
            Grid.SetColumn(action, 0);
            line.Children.Add(action);
        }

        row.Children.Add(line);
    }

    public MessagePart Part
    {
        get => GetValue(PartProperty);
        set => SetValue(PartProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PartProperty)
        {
            ApplyPart();
            StartWebIfNeeded();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_reading is not null)
        {
            _reading.PropertyChanged -= OnReadingChanged;
            _reading.ThreadChanged -= OnThreadChanged;
        }

        _reading = DataContext as ReadingViewModel;
        if (_reading is not null)
        {
            _reading.PropertyChanged += OnReadingChanged;
            _reading.ThreadChanged += OnThreadChanged;
        }

        UpdateBuiltInRenderer();
        ShowBodyText();
        StartWebIfNeeded();
        ShowInWeb();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this)?.DataContext is ShellViewModel shell)
        {
            _shell = shell;
            _shell.PropertyChanged += OnShellChanged;
        }

        if (TopLevel.GetTopLevel(this) is Window window)
        {
            _window = window;
            window.Activated += OnWindowActivated;
        }

        if (Avalonia.Application.Current is { } app)
        {
            app.ActualThemeVariantChanged += OnThemeChanged;
            AppearanceService.ColorsChanged += OnThemeChanged;
        }

        StartWebIfNeeded();
    }

    /// <summary>A window brought back (restored, shown again from the tray…): the web view's engine is told it shows.</summary>
    private void OnWindowActivated(object? sender, EventArgs e) => UpdateNativeVisibility();

    /// <summary>The conversation page follows the theme of the window (its cards, not the messages).</summary>
    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (_reading is { IsThread: true } or { ShowText: true })
        {
            SchedulePost();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
            _shell = null;
        }

        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
            _window = null;
        }

        if (Avalonia.Application.Current is { } app)
        {
            app.ActualThemeVariantChanged -= OnThemeChanged;
            AppearanceService.ColorsChanged -= OnThemeChanged;
        }

        base.OnDetachedFromVisualTree(e);
        CloseWebViews();
    }

    /// <summary>
    /// A view taken out of its window (window closed, page left) closes its web views: kept, each one would
    /// stay alive, hidden, with its own engine process, until the application quits. Shown again, the view
    /// starts a new one.
    /// </summary>
    private void CloseWebViews()
    {
        var web = _web;
        var preview = _previewWeb;
        ReaderHost.Child = null;
        PreviewHost.Child = null;
        _web = null;
        _previewWeb = null;
        _previewStarting = null;
        _webReady = false;
        _webWasShown = false;
        _shownConversation = null;
        web?.Dispose();
        preview?.Dispose();
    }

    private void ApplyPart()
    {
        InlineContent.IsVisible = Part != MessagePart.Body;
        InlineBody.IsVisible = Part == MessagePart.All;
        FillBody.IsVisible = Part == MessagePart.Body;
        UpdateBuiltInRenderer();
    }

    /// <summary>The built-in renderer parses the HTML only where it is shown: never under the web view.</summary>
    private void UpdateBuiltInRenderer()
    {
        if (Part == MessagePart.All && _reading?.UsesWebView != true)
        {
            if (!HtmlBody.IsSet(HtmlLabel.TextProperty))
            {
                HtmlBody.Bind(HtmlLabel.TextProperty, new Binding(nameof(ReadingViewModel.Html)));
            }
        }
        else
        {
            HtmlBody.ClearValue(HtmlLabel.TextProperty);
        }
    }

    /// <summary>
    /// Without the web view, the text of the message shows in a text block: the addresses written in it are
    /// underlined, and a click on one opens it like any link (the real address is shown first).
    /// </summary>
    private void ShowBodyText()
    {
        var text = _reading?.Body ?? string.Empty;
        _bodyLinks = TextLinks.Find(text);
        foreach (var block in new[] { ReadingBody, FillReadingBody })
        {
            Shirmail.Desktop.Controls.LinkTextBlock.Fill(block, text, _bodyLinks);
        }
    }

    /// <summary>The link under a point of a text block, or null.</summary>
    private TextLink? BodyLinkAt(SelectableTextBlock block, Point point) => Shirmail.Desktop.Controls.LinkTextBlock.LinkAt(block, _bodyLinks, point);

    /// <summary>A click on an address, not the end of a selection.</summary>
    private void OnBodyTextReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is SelectableTextBlock block && e.InitialPressMouseButton == MouseButton.Left
            && block.SelectionStart == block.SelectionEnd && BodyLinkAt(block, e.GetPosition(block)) is { } link)
        {
            OpenLink(link.Address);
        }
    }

    private void OnBodyTextMoved(object? sender, PointerEventArgs e)
    {
        if (sender is SelectableTextBlock block)
        {
            block.Cursor = BodyLinkAt(block, e.GetPosition(block)) is null ? Cursor.Default : LinkCursor;
        }
    }

    private static readonly Cursor LinkCursor = new(StandardCursorType.Hand);

    internal static bool IsAllowedImage(string? source) =>
        source is not null && source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
        && !source.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase);

    private void OnImageLoad(object? sender, HtmlRendererRoutedEventArgs<HtmlImageLoadEventArgs> e)
    {
        if (!IsAllowedImage(e.Event.Src))
        {
            // Handled without a callback: the renderer shows nothing and downloads nothing.
            e.Event.Handled = true;
        }
    }

    private void OnLinkClicked(object? sender, HtmlRendererRoutedEventArgs<HtmlLinkClickedEventArgs> e)
    {
        e.Event.Handled = true;
        OpenLink(e.Event.Link);
    }

    /// <summary>Only the view where the link was clicked opens it: other views show the same message.</summary>
    private void OpenLink(string? link) => UiTasks.Observe(OpenLinkAsync(link));

    internal async Task OpenLinkAsync(string? link)
    {
        if (_reading is not { } reading || await reading.ApproveLinkAsync(link) is not { } uri)
        {
            return;
        }

        if (LaunchOverride is { } launch)
        {
            await launch(uri);
        }
        else if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            await launcher.LaunchUriAsync(uri);
        }
    }

    /// <summary>Replaces the system launcher in tests, which count what would open.</summary>
    internal Func<Uri, Task>? LaunchOverride { get; set; }

    private void OnReadingChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReadingViewModel.Html):
            case nameof(ReadingViewModel.IsThread):
            case nameof(ReadingViewModel.ShowText):
                SchedulePost();
                break;
            case nameof(ReadingViewModel.Body):
                ShowBodyText();
                SchedulePost();
                break;
            case nameof(ReadingViewModel.UsesWebView):
                UpdateBuiltInRenderer();
                break;
            case nameof(ReadingViewModel.Preview):
                ShowPreview();
                break;
        }
    }

    private void OnThreadChanged(object? sender, EventArgs e) => SchedulePost();

    /// <summary>
    /// Changes come in bursts (a message loads, its images, its neighbours): one post for all. At normal priority:
    /// a phone can keep lower priorities waiting for as long as it has something to draw, and the page then kept
    /// the message shown before.
    /// </summary>
    private void SchedulePost()
    {
        if (_postScheduled)
        {
            return;
        }

        _postScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _postScheduled = false;
            ShowInWeb();
        }, DispatcherPriority.Normal);
    }

    /// <summary>
    /// The web view is hidden with its area (no message, several selected, a preview…): when it shows
    /// again, the page is given its content once more, which makes it paint again.
    /// </summary>
    private void OnWebLayoutUpdated(object? sender, EventArgs e)
    {
        var shown = _web?.IsEffectivelyVisible == true;
        if (shown && !_webWasShown)
        {
            HtmlEditorSupport.SetEngineVisible(_web, true);
            SchedulePost();
        }

        _webWasShown = shown;
    }

    /// <summary>A native view paints over everything in the window: it steps aside while a dialog is shown.</summary>
    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.HasOverlay) or nameof(ShellViewModel.IsStarting))
        {
            UpdateNativeVisibility();
            StartWebIfNeeded();
        }
    }

    /// <summary>
    /// A WebView2 created hidden stays black for the whole session: the web view is created only once nothing
    /// covers it (loading screen, dialog), and then created visible.
    /// </summary>
    internal static bool IsCovered(ShellViewModel? shell) => shell is { HasOverlay: true } or { IsStarting: true };

    /// <summary>Native views ignore what is drawn over them: only the one in use shows, and none under a dialog.</summary>
    private void UpdateNativeVisibility()
    {
        var overlay = IsCovered(_shell);
        var previewing = _reading?.IsPreviewing == true;
        var webPreview = previewing && _reading?.Preview?.IsImage != true;
        if (_web is not null)
        {
            _web.IsVisible = !overlay && !previewing;
            HtmlEditorSupport.SetEngineVisible(_web, _web.IsEffectivelyVisible);
        }

        if (_previewWeb is not null)
        {
            _previewWeb.IsVisible = !overlay && webPreview;
            HtmlEditorSupport.SetEngineVisible(_previewWeb, _previewWeb.IsEffectivelyVisible);
        }
    }

    /// <summary>Shows the attachment the view model asks for, or leaves the preview for the message.</summary>
    private async void ShowPreview()
    {
        if (Part != MessagePart.Body)
        {
            return;
        }

        _previewAddress = _reading?.Preview?.Address;
        UpdateNativeVisibility();
        if (_reading?.Preview is { IsImage: true })
        {
            // Shown by the application: the web view of an earlier preview lets its file go.
            _previewWeb?.Navigate(new Uri("about:blank"));
            return;
        }

        if (_reading?.WebView is not { ProfileDirectory: { } profile })
        {
            return;
        }

        try
        {
            if (_previewWeb is null && _previewAddress is not null)
            {
                _previewStarting ??= StartPreviewWebAsync(profile);
            }

            if (_previewStarting is not null)
            {
                await _previewStarting;
            }

            // The file is released when the preview closes, so its temporary copy can be deleted.
            _previewWeb?.Navigate(_previewAddress ?? new Uri("about:blank"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The web view could not start: back to the message, the user can still save the file.
            PreviewHost.Child = null;
            _previewWeb = null;
            _previewStarting = null;
            if (_reading?.ClosePreviewCommand is { } close && close.CanExecute(null))
            {
                close.Execute(null);
            }
        }
    }

    private async Task StartPreviewWebAsync(string profile)
    {
        // Created visible (created hidden, an embedded web view stays black), in the same private profile
        // as the reader. No script: an HTML or SVG attachment shows as a page, never runs.
        var web = new NativeWebView.Controls.NativeWebView { IsVisible = _shell is not ({ HasOverlay: true } or { IsStarting: true }) };
        HtmlEditorSupport.Configure(web, profile);
        web.InstanceConfiguration.ControllerOptions.IsJavaScriptEnabled = false;
        web.IsDevToolsEnabled = false;
        web.NavigationStarted += (_, args) => args.Cancel = !IsPreviewNavigation(args.Uri, _previewAddress);
        web.NewWindowRequested += (_, args) => args.Handled = true;
        web.WebResourceRequested += OnPreviewResourceRequested;
        PreviewHost.Child = web;
        _previewWeb = web;
        await web.InitializeAsync();
        HtmlEditorSupport.SetEngineVisible(web, web.IsEffectivelyVisible);
    }

    /// <summary>The preview goes to its file, or to a blank page when it closes; nowhere else (a link of a PDF…).</summary>
    internal static bool IsPreviewNavigation(Uri? uri, Uri? previewed) =>
        uri is not null && (uri.AbsoluteUri == "about:blank" || (previewed is not null && uri.IsFile && uri.LocalPath == previewed.LocalPath));

    /// <summary>The previewed file only: an HTML attachment fetches no image, style or tracker.</summary>
    private void OnPreviewResourceRequested(object? sender, NativeWebViewResourceRequestedEventArgs e)
    {
        if (e.Uri is { Scheme: "data" } || IsPreviewNavigation(e.Uri, _previewAddress))
        {
            return;
        }

        e.Handled = true;
        e.StatusCode = 403;
        e.ContentType = "text/plain";
        e.ResponseBody = string.Empty;
    }

    private async void StartWebIfNeeded()
    {
        if (Part != MessagePart.Body || _web is not null || _webStarting || VisualRoot is null || IsCovered(_shell)
            || _reading is not { UsesWebView: true, WebView: { ReaderPage: { } page, ProfileDirectory: { } profile } } reading)
        {
            return;
        }

        _webStarting = true;
        var web = new NativeWebView.Controls.NativeWebView { IsVisible = true };
        try
        {
            // Embedded mode: composited modes of NativeWebView 12.0.4.9 render a test pattern on Windows.
            // Created visible (created hidden, it stays black); fills a fixed area and scrolls itself.
            HtmlEditorSupport.Configure(web, profile);
            web.IsDevToolsEnabled = false;
            _readerDirectory = Path.GetDirectoryName(Path.GetFullPath(page));
            web.NavigationStarted += (_, args) => args.Cancel = !IsReaderFile(args.Uri, "reader.html");
            web.NewWindowRequested += (_, args) => args.Handled = true;
            web.WebResourceRequested += OnResourceRequested;
            web.WebMessageReceived += OnWebMessage;
            web.NavigationCompleted += OnReaderNavigationCompleted;
            web.LayoutUpdated += OnWebLayoutUpdated;
            ReaderHost.Child = web;
            _web = web;
            _readerPage = new Uri(page);
            await web.InitializeAsync();
            web.Navigate(_readerPage);
            HtmlEditorSupport.SetEngineVisible(web, web.IsEffectivelyVisible);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ReferenceEquals(_web, web))
        {
            // Closed while it started (the view left its window): nothing to fall back to.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Missing WebView2 runtime, WebKitGTK, sandbox refusal…: the built-in renderer shows the message.
            ReaderHost.Child = null;
            _web = null;
            reading.OnWebViewFailed();
        }
        finally
        {
            _webStarting = false;
        }
    }

    /// <summary>
    /// The web view's page process died (memory, GPU driver…): the page stays blank until it is
    /// loaded again, then it says it is ready and gets the message shown.
    /// </summary>
    private void OnReaderNavigationCompleted(object? sender, NativeWebViewNavigationCompletedEventArgs e)
    {
        if (e.IsSuccess || e.Error != "browser-process-failed" || _web is not { } web || _readerPage is null)
        {
            return;
        }

        _webReady = false;
        try
        {
            web.Navigate(_readerPage);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The browser process itself is gone: the built-in renderer shows the message.
            ReaderHost.Child = null;
            _web = null;
            _reading?.OnWebViewFailed();
        }
    }

    private bool IsReaderFile(Uri? uri, params string[] names) =>
        uri is { IsFile: true } && _readerDirectory is not null
        && string.Equals(Path.GetDirectoryName(uri.LocalPath), _readerDirectory, StringComparison.OrdinalIgnoreCase)
        && names.Contains(Path.GetFileName(uri.LocalPath), StringComparer.OrdinalIgnoreCase);

    /// <summary>Second barrier after the page's policy: the reader's two files and data URIs, nothing else.</summary>
    private void OnResourceRequested(object? sender, NativeWebViewResourceRequestedEventArgs e)
    {
        if (e.Uri is { Scheme: "data" } || IsReaderFile(e.Uri, "reader.html", "reader.js") || WebFonts.IsFont(e.Uri, _readerDirectory))
        {
            return;
        }

        e.Handled = true;
        e.StatusCode = 403;
        e.ContentType = "text/plain";
        e.ResponseBody = string.Empty;
    }

    private async void ShowInWeb()
    {
        if (_web is null || !_webReady || _reading is null)
        {
            return;
        }

        string payload;
        if (_reading.IsThread && _reading.Message is not null)
        {
            var model = _reading.BuildThreadPage();
            var fresh = model.ConversationId != _shownConversation;
            _shownConversation = model.ConversationId;
            payload = JsonSerializer.Serialize(new { type = "thread", fresh, model, colors = ThreadColors(model) }, ThreadJson);
        }
        else if (_reading.ShowText)
        {
            // The text of the message, on the colours of the theme; the page makes links of the addresses in it.
            _shownConversation = null;
            payload = JsonSerializer.Serialize(new { type = "show", text = _reading.Body, colors = PageColors(ThreadBrushes) });
        }
        else
        {
            _shownConversation = null;
            payload = JsonSerializer.Serialize(new { type = "show", html = _reading.Html ?? string.Empty });
        }

        try
        {
            await _web.PostWebMessageAsStringAsync(payload);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // The page is being reloaded: it asks for the message again once ready.
        }
    }

    private static readonly JsonSerializerOptions ThreadJson = new(JsonSerializerDefaults.Web);

    // Colours of the conversation page, from the theme: the cards follow it, the messages stay on white.
    private static readonly string[] ThreadBrushes =
    [
        "Brush.Surface.App", "Brush.Surface.Card", "Brush.Surface.Hover", "Brush.Border", "Brush.Divider",
        "Brush.Text.Primary", "Brush.Text.Secondary", "Brush.Text.Link", "Brush.Primary", "Brush.Primary.Foreground",
        "Brush.Html.Background", "Brush.Html.Foreground", "Brush.Warning", "Brush.Selection.Accent",
    ];

    private Dictionary<string, string> ThreadColors(ThreadPageModel model)
    {
        var keys = ThreadBrushes
            .Concat(model.Items.Where(i => i.AvatarBrushKey.Length > 0).SelectMany(i => new[] { i.AvatarBrushKey, i.AvatarBrushKey + ".Foreground" }))
            .Concat(model.Items.SelectMany(i => i.Files).Select(f => f.KindBrushKey))
            .Distinct(StringComparer.Ordinal);
        return PageColors(keys);
    }

    private Dictionary<string, string> PageColors(IEnumerable<string> keys)
    {
        var colors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (WebColors.Find(this, key, ActualThemeVariant) is { } color)
            {
                colors[key] = color;
            }
        }

        return colors;
    }

    /// <summary>A request from a card of the conversation; the id and index come from the page and are checked.</summary>
    private void RunThreadRequest(ReaderMessage message)
    {
        if (_reading is not { } reading)
        {
            return;
        }

        switch (message.Type)
        {
            case "toggle":
                UiTasks.Observe(reading.ToggleCardAsync(message.Id));
                break;
            case "older":
                reading.ShowOlder();
                break;
            case "expandAll":
                UiTasks.Observe(reading.ExpandAllAsync(true));
                break;
            case "collapseAll":
                UiTasks.Observe(reading.ExpandAllAsync(false));
                break;
            case "file":
                UiTasks.Observe(reading.OpenCardAttachmentAsync(message.Id, message.Index, message.Save));
                break;
            case "images":
                UiTasks.Observe(reading.LoadCardImagesAsync(message.Id));
                break;
            case "action" when Enum.TryParse<ThreadAction>(message.Action, ignoreCase: false, out var action) && Enum.IsDefined(action):
                reading.RequestCardAction(message.Id, action);
                break;
        }
    }

    private void OnWebMessage(object? sender, NativeWebViewMessageReceivedEventArgs e)
    {
        ReaderMessage message;
        try
        {
            message = ReaderMessage.Parse(e.Message ?? e.Json ?? string.Empty);
        }
        catch (JsonException)
        {
            return;
        }

        switch (message.Type)
        {
            case "ready":
                _webReady = true;
                HtmlEditorSupport.SetEngineVisible(_web, _web?.IsEffectivelyVisible == true);
                ShowInWeb();
                break;
            case "link":
                OpenLink(message.Text);
                break;
            case "key":
                RunShortcut(message);
                break;
            default:
                RunThreadRequest(message);
                break;
        }
    }

    /// <summary>The Copy button of the code card: the only way the code reaches the clipboard.</summary>
    private async void OnCopyLoginCode(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ReadingViewModel { LoginCode: { } card })
        {
            await card.CopyAsync(TextClipboards.For(this));
        }
    }

    /// <summary>
    /// A key pressed in the message runs the shortcut it would run elsewhere, as set in the settings: the main window's
    /// (the list's included: they act on the message shown, which is the one selected), or the message window's.
    /// </summary>
    internal void RunShortcut(ReaderMessage message)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || message.Text is not { Length: > 0 } text)
        {
            return;
        }

        var modifiers = (message.Ctrl ? KeyModifiers.Control : KeyModifiers.None)
            | (message.Shift ? KeyModifiers.Shift : KeyModifiers.None)
            | (message.Alt ? KeyModifiers.Alt : KeyModifiers.None);
        var character = !message.Ctrl && !message.Alt && text.Length <= 2 && !char.IsControl(text[0]);
        Shortcuts.ShortcutGesture gesture;
        if (character)
        {
            gesture = Shortcuts.ShortcutGesture.ForCharacter(text);
        }
        else if (ReaderMessage.ToKey(text) is { } key)
        {
            gesture = Shortcuts.ShortcutGesture.ForKey(key, modifiers);
        }
        else
        {
            return;
        }

        var ran = top.DataContext switch
        {
            ShellViewModel shell when !character || shell.Overlay is null =>
                shell.Shortcuts.TryRun(gesture, shell, scope => shell.IsShortcutScopeActive(scope, listFocused: true), repeated: false),
            MessageWindowViewModel { Shortcuts: { } shortcuts } window =>
                shortcuts.TryRun(gesture, window, scope => scope == Shortcuts.ShortcutScope.MessageWindow, repeated: false),
            _ => false,
        };
        if (ran || ReaderMessage.ToKey(text) is not { } pressed)
        {
            return;
        }

        // The keys every window keeps (Escape closes what is open).
        foreach (var binding in top.KeyBindings)
        {
            if (binding.Gesture is { } fixedGesture && fixedGesture.Key == pressed && fixedGesture.KeyModifiers == modifiers
                && binding.Command is { } command && command.CanExecute(binding.CommandParameter))
            {
                command.Execute(binding.CommandParameter);
                return;
            }
        }
    }
}

/// <summary>A message from the reader page; untrusted input, only the known fields are read.</summary>
internal sealed record ReaderMessage(string Type, string? Text, bool Ctrl, bool Shift, bool Alt)
{
    /// <summary>The card a conversation request is about (the page's own copy of a message id).</summary>
    public string? Id { get; init; }

    /// <summary>Position of an attachment in its message.</summary>
    public int Index { get; init; } = -1;

    /// <summary>Save the attachment rather than open it.</summary>
    public bool Save { get; init; }

    /// <summary>Reply, ReplyAll or Forward.</summary>
    public string? Action { get; init; }

    public static ReaderMessage Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || ReadString(root, "type") is not { } type)
        {
            throw new JsonException("Not a reader message.");
        }

        return new ReaderMessage(type, ReadString(root, "href") ?? ReadString(root, "key"), ReadBool(root, "ctrl"), ReadBool(root, "shift"), ReadBool(root, "alt"))
        {
            Id = ReadString(root, "id") is { Length: > 0 and <= 32 } id ? id : null,
            Index = root.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var value) && value is >= 0 and < 10_000 ? value : -1,
            Save = ReadBool(root, "save"),
            Action = ReadString(root, "action") is { Length: <= 16 } action ? action : null,
        };
    }

    /// <summary>The Avalonia key of a DOM <c>KeyboardEvent.key</c>, for the keys shortcuts use.</summary>
    public static Key? ToKey(string? name) => name switch
    {
        null or "" => null,
        { Length: 1 } when char.IsAsciiLetter(name[0]) => Key.A + (char.ToUpperInvariant(name[0]) - 'A'),
        { Length: 1 } when char.IsAsciiDigit(name[0]) => Key.D0 + (name[0] - '0'),
        "Escape" => Key.Escape,
        "Enter" => Key.Enter,
        "Delete" => Key.Delete,
        "Backspace" => Key.Back,
        "/" => Key.Oem2,
        _ when name.Length is 2 or 3 && name[0] == 'F' && int.TryParse(name.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 12 => Key.F1 + (f - 1),
        _ => null,
    };

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool ReadBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

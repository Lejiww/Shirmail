// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using NativeWebView.Controls;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.Views;

/// <summary>
/// View glue between the native toolbar, the compose view model and the editor page in the system
/// web view. The page is locked down: only <c>editor.html</c> may load (every other navigation and
/// any new window is refused), it fetches nothing but its own script and data URIs, developer tools
/// are off, and nothing but the editor's own messages is trusted. If the web view cannot start, the message falls back to plain text.
/// </summary>
public sealed partial class HtmlEditorView : UserControl
{
    private static readonly string[] Toggles = ["bold", "italic", "underline", "strike", "bulletList", "orderedList", "blockquote", "link"];

    private IRichTextHost? _compose;
    private NativeWebView.Controls.NativeWebView? _web;
    private Uri? _page;
    private bool _ready;
    private bool _suspended;

    public HtmlEditorView()
    {
        InitializeComponent();
        BuildSwatches(ColorSwatches, "Editor.Color.", 8, "color");
        BuildSwatches(HighlightSwatches, "Editor.Highlight.", 4, "highlight");
        if (DeviceTraits.IsPhone && Toolbar.Child is WrapPanel tools)
        {
            // One row that slides sideways under the finger, instead of three rows taking the screen.
            Toolbar.Child = null;
            Toolbar.Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = tools,
            };
            Toolbar.Padding = new Thickness(6, 2);
        }
    }

    /// <summary>Hides the native web view while a dialog is shown over the editor (it would paint over it).</summary>
    public bool IsSuspended
    {
        get => _suspended;
        set
        {
            _suspended = value;
            UpdateShown();
        }
    }

    /// <summary>
    /// On a phone, the system's web view paints over everything of the application: a list, a menu or the
    /// suggestions opened over the text would be hidden under it. The text steps aside while one is open.
    /// </summary>
    private static bool IsCovered => DeviceTraits.IsPhone && PopupWatch.AnyOpen;

    private bool _shown = true;
    private Services.WebViewEngine? _engine;

    private void UpdateShown()
    {
        var shown = !_suspended && !IsCovered;
        if (_web is null || shown == _shown)
        {
            return;
        }

        _shown = shown;
        _web.IsVisible = shown;
        _engine?.Refresh();
    }

    private void OnPopupsChanged(object? sender, EventArgs e) => UpdateShown();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_compose is not null)
        {
            _compose.ImagePicked -= OnImagePicked;
            _compose.ContentReplaced -= OnContentReplaced;
            _compose.TemplateInserted -= OnTemplateInserted;
            _compose.FlushEditor = null;
        }

        _compose = DataContext as IRichTextHost;
        if (_compose is not null)
        {
            _compose.ImagePicked += OnImagePicked;
            _compose.ContentReplaced += OnContentReplaced;
            _compose.TemplateInserted += OnTemplateInserted;
            _compose.FlushEditor = FlushAsync;
        }
    }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Avalonia.Application.Current is { } app)
        {
            app.ActualThemeVariantChanged += OnThemeChanged;
            AppearanceService.ColorsChanged += OnThemeChanged;
        }

        PopupWatch.Changed += OnPopupsChanged;
        if (_web is null && _compose?.Editor is { EditorPage: { } page, ProfileDirectory: { } profile })
        {
            await StartAsync(page, profile);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Avalonia.Application.Current is { } app)
        {
            app.ActualThemeVariantChanged -= OnThemeChanged;
            AppearanceService.ColorsChanged -= OnThemeChanged;
        }

        PopupWatch.Changed -= OnPopupsChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private async Task StartAsync(string page, string profile)
    {
        try
        {
            _page = new Uri(page);
            _shown = !_suspended && !IsCovered;
            var web = new NativeWebView.Controls.NativeWebView { IsVisible = _shown };
            Services.HtmlEditorSupport.Configure(web, profile);
            web.IsDevToolsEnabled = false;
            web.NavigationStarted += (_, args) => args.Cancel = !IsEditorPage(args.Uri);
            web.NewWindowRequested += (_, args) => args.Handled = true;
            web.WebResourceRequested += OnResourceRequested;
            web.WebMessageReceived += OnWebMessage;
            WebHost.Child = web;
            _web = web;
            _engine = new Services.WebViewEngine(web);
            await web.InitializeAsync();
            _engine.Refresh();
            web.Navigate(_page);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Missing WebView2 runtime, WebKitGTK, sandbox refusal…: keep writing as plain text.
            WebHost.Child = null;
            _web = null;
            _engine = null;
            _compose?.OnEditorUnavailable();
        }
    }

    private bool IsEditorPage(Uri? uri) =>
        uri is { IsFile: true } && _page is not null && string.Equals(uri.LocalPath, _page.LocalPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>What the editor page may load: the page itself, its script next to it, and data URIs.</summary>
    internal static bool IsEditorResource(Uri? uri, Uri page)
    {
        if (uri is { Scheme: "data" })
        {
            return true;
        }

        if (uri is not { IsFile: true } || !page.IsFile
            || !string.Equals(System.IO.Path.GetDirectoryName(uri.LocalPath), System.IO.Path.GetDirectoryName(page.LocalPath), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var name = System.IO.Path.GetFileName(uri.LocalPath);
        return string.Equals(name, System.IO.Path.GetFileName(page.LocalPath), StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "editor.js", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Second barrier after the page's policy: anything else is refused.</summary>
    private void OnResourceRequested(object? sender, NativeWebView.Core.NativeWebViewResourceRequestedEventArgs e)
    {
        if (_page is not null && (IsEditorResource(e.Uri, _page) || WebFonts.IsFont(e.Uri, System.IO.Path.GetDirectoryName(_page.LocalPath))))
        {
            return;
        }

        e.Handled = true;
        e.StatusCode = 403;
        e.ContentType = "text/plain";
        e.ResponseBody = string.Empty;
    }

    private void OnWebMessage(object? sender, NativeWebView.Core.NativeWebViewMessageReceivedEventArgs e)
    {
        var text = e.Message ?? e.Json;
        if (string.IsNullOrEmpty(text) || _compose is not { } compose)
        {
            return;
        }

        EditorMessage message;
        try
        {
            message = EditorMessage.Parse(text);
        }
        catch (JsonException)
        {
            return;
        }

        switch (message.Type)
        {
            case "ready":
                _ready = true;
                Post(new
                {
                    type = "init",
                    html = compose.HtmlBody ?? string.Empty,
                    placeholder = compose.EditorPlaceholder,
                    label = compose.EditorLabel,
                    dark = IsDark(),
                    colors = EditorColors(),
                });
                break;
            case "changed":
                compose.OnEditorChanged(message.Html ?? string.Empty, message.Text ?? string.Empty, message.Own, message.OwnHtml);
                break;
            case "state":
                ApplyState(message.Root);
                break;
            case "shortcut":
                OnShortcut(message.Name);
                break;
            case "imageRejected":
                compose.OnEditorImageRejected();
                break;
            case "attach":
                UiTasks.Observe(AttachAsync(message, compose));
                break;
            case "attachTooLarge":
                compose.OnEditorAttachmentTooLarge();
                break;
        }
    }

    /// <summary>A pasted or dropped file: decoded away from the UI thread (it can weigh megabytes).</summary>
    private static async Task AttachAsync(EditorMessage message, IRichTextHost compose)
    {
        var unnamed = compose.PastedFileName;
        if (await Task.Run(() => message.ToAttachment(unnamed)).ConfigureAwait(true) is { } file)
        {
            compose.AddFiles([file]);
        }
    }

    private async void OnShortcut(string? name)
    {
        if (_compose is not { } compose)
        {
            return;
        }

        if (name == "link")
        {
            LinkTool.Flyout?.ShowAt(LinkTool);
            return;
        }

        if (name is not null)
        {
            await compose.OnEditorShortcutAsync(name);
        }
    }

    /// <summary>Reads the editor's current content, so the last keystrokes are never lost.</summary>
    private async Task FlushAsync()
    {
        if (_web is null || !_ready || _compose is null)
        {
            return;
        }

        var result = await _web.ExecuteScriptAsync("JSON.stringify(window.shirmail.content())");
        if (EditorMessage.ParseScriptResult(result) is { } content)
        {
            _compose.OnEditorChanged(content.Html ?? string.Empty, content.Text ?? string.Empty, content.Own, content.OwnHtml);
        }
    }

    private void OnTool(object? sender, RoutedEventArgs e)
    {
        var (command, value) = sender switch
        {
            Button button => (button.Tag as string, button.CommandParameter as string),
            MenuItem item => (item.Tag as string, item.CommandParameter as string),
            _ => (null, null),
        };
        if (sender is ToggleButton toggle)
        {
            // The editor says what is active (state message): a click alone does not decide it.
            toggle.IsChecked = toggle.IsChecked != true;
        }

        if (command is not null)
        {
            Exec(command, value);
            ColorTool.Flyout?.Hide();
            HighlightTool.Flyout?.Hide();
        }
    }

    private void OnApplyLink(object? sender, RoutedEventArgs e)
    {
        var address = LinkAddressBox.Text?.Trim() ?? string.Empty;
        var valid = Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";
        LinkError.IsVisible = !valid;
        if (valid)
        {
            Exec("link", address);
            LinkTool.Flyout?.Hide();
        }
    }

    private void OnRemoveLink(object? sender, RoutedEventArgs e)
    {
        Exec("link", string.Empty);
        LinkTool.Flyout?.Hide();
    }

    private void OnImagePicked(object? sender, string dataUri) => Exec("image", dataUri);

    private void OnTemplateInserted(object? sender, (string Text, string Html) template)
    {
        if (_web is not null)
        {
            Exec("insertContent", template.Html);
        }
    }

    /// <summary>The content changes outside the editor (another sender's signature, another template).</summary>
    private void OnContentReplaced(object? sender, string html) => Post(new { type = "setContent", html });

    private void Exec(string command, string? value = null) => Post(new { type = "exec", command, value });

    private async void Post(object message)
    {
        if (_web is null || !_ready)
        {
            return;
        }

        try
        {
            await _web.PostWebMessageAsStringAsync(JsonSerializer.Serialize(message));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // The page is being torn down or reloaded: it asks again once ready.
        }
    }

    /// <summary>Reflects the editor's state on the toolbar: active styles, table and undo commands.</summary>
    internal void ApplyState(JsonElement state)
    {
        foreach (var name in Toggles)
        {
            var active = state.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
            var button = name switch
            {
                "bold" => BoldTool,
                "italic" => ItalicTool,
                "underline" => UnderlineTool,
                "strike" => StrikeTool,
                "bulletList" => BulletListTool,
                "orderedList" => OrderedListTool,
                "blockquote" => QuoteTool,
                _ => LinkTool,
            };
            button.IsChecked = active;
        }

        var inTable = state.TryGetProperty("table", out var table) && table.ValueKind == JsonValueKind.True;
        foreach (var item in new[] { TableAddRow, TableAddColumn, TableDeleteRow, TableDeleteColumn, TableDelete })
        {
            item.IsEnabled = inTable;
        }

        UndoTool.IsEnabled = state.TryGetProperty("canUndo", out var undo) && undo.ValueKind == JsonValueKind.True;
        RedoTool.IsEnabled = state.TryGetProperty("canRedo", out var redo) && redo.ValueKind == JsonValueKind.True;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Post(new { type = "theme", dark = IsDark(), colors = EditorColors() });

    private static bool IsDark() => Avalonia.Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    // Colours of the editor page (CSS variable, theme brush): the page follows the application theme.
    private static readonly (string Name, string Brush)[] PageBrushes =
    [
        ("text", "Brush.Text.Primary"), ("muted", "Brush.Text.Secondary"), ("surface", "Brush.Surface.Card"),
        ("border", "Brush.Border"), ("link", "Brush.Text.Link"), ("quote", "Brush.Text.Secondary"),
        ("selection", "Brush.Selection"), ("html-background", "Brush.Html.Background"), ("html-text", "Brush.Html.Foreground"),
    ];

    /// <summary>The page's colours in the current theme, as CSS <c>rgba()</c> values.</summary>
    internal Dictionary<string, string> EditorColors()
    {
        var theme = Avalonia.Application.Current?.ActualThemeVariant ?? ActualThemeVariant;
        var colors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, brush) in PageBrushes)
        {
            if (WebColors.Find(this, brush, theme) is { } value)
            {
                colors[name] = value;
            }
        }

        return colors;
    }

    private void BuildSwatches(WrapPanel panel, string prefix, int count, string command)
    {
        for (var i = 1; i <= count; i++)
        {
            if (Avalonia.Application.Current?.TryGetResource(prefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture), null, out var value) != true
                || value is not Color color)
            {
                continue;
            }

            var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            var swatch = new Button { Tag = command, CommandParameter = hex, Background = new SolidColorBrush(color) };
            swatch.Classes.Add("swatch");
            // Named by its colour in the user's language (editor.color.1, editor.highlight.1...).
            var key = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"editor.{command}.{i}");
            if (new TrExtension(key).ProvideValue(null!) is BindingBase name)
            {
                swatch.Bind(AutomationProperties.NameProperty, name);
                swatch.Bind(ToolTip.TipProperty, name);
            }
            swatch.Click += OnTool;
            panel.Children.Add(swatch);
        }
    }
}

/// <summary>A message from the editor page; untrusted input, only the known fields are read.</summary>
internal sealed record EditorMessage(string Type, string? Html, string? Text, string? Name, JsonElement Root)
{
    /// <summary>What the user wrote, without the quoted original.</summary>
    public string? Own => Read(Root, "own");

    /// <summary>What the user wrote, formatted, without the quoted original nor the signature.</summary>
    public string? OwnHtml => Read(Root, "ownHtml");

    /// <summary>
    /// A file pasted or dropped into the editor, to attach. The name is reduced to a bare file name and the type
    /// is derived from it (the page is not trusted for either); null when the content is not valid base64 or too large.
    /// </summary>
    public PickedFile? ToAttachment(string unnamed)
    {
        if (Read(Root, "data") is not { } data || data.Length > (ComposeRules.MaxAttachmentBytes / 3 * 4) + 4)
        {
            return null;
        }

        byte[] content;
        try
        {
            content = Convert.FromBase64String(data);
        }
        catch (FormatException)
        {
            return null;
        }

        var name = System.IO.Path.GetFileName((Name ?? string.Empty).Replace('\\', '/').Split('/')[^1]).Trim();
        name = string.IsNullOrEmpty(name) ? unnamed : name.Length > 200 ? name[^200..] : name;
        return new PickedFile(name, ContentTypes.FromFileName(name), content);
    }

    public static EditorMessage Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        var root = document.RootElement.Clone();
        if (root.ValueKind != JsonValueKind.Object || Read(root, "type") is not { } type)
        {
            throw new JsonException("Not an editor message.");
        }

        return new EditorMessage(type, Read(root, "html"), Read(root, "text"), Read(root, "name"), root);
    }

    /// <summary>Result of <c>ExecuteScriptAsync("JSON.stringify(...)")</c>: a JSON string holding the content object.</summary>
    public static EditorMessage? ParseScriptResult(string? result)
    {
        if (string.IsNullOrEmpty(result) || result == "null")
        {
            return null;
        }

        try
        {
            if (JsonSerializer.Deserialize<string>(result) is not { } inner)
            {
                return null;
            }

            // The content object read as such; whatever "type" it carries, it is the editor's content.
            using var document = JsonDocument.Parse(inner, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement.Clone();
            return root.ValueKind == JsonValueKind.Object
                ? new EditorMessage("content", Read(root, "html"), Read(root, "text"), Read(root, "name"), root)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Read(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;

namespace Shirmail.Desktop.Services;

/// <summary>
/// Keeps the engine of a system web view in step with its control. The engine does not follow it by itself: once told
/// it is hidden, it paints nothing, however visible its control has become since, until it is told otherwise.
/// <para>
/// What shows or hides a control is often not the control itself (a parent, a page, a dialog), and is settled after the
/// code that asked for it ran. The two are therefore compared after every layout pass, which follows any of these
/// changes, and the engine is told as soon as it was last told something else.
/// </para>
/// </summary>
public sealed class WebViewEngine
{
    private readonly Control _view;
    private readonly Func<bool, bool> _tell;

    // What the engine was last told; null while it could not be told anything (it is still starting).
    private bool? _told;
    private bool _wasShown;

    public WebViewEngine(NativeWebView.Controls.NativeWebView web)
        : this(web, shown => HtmlEditorSupport.SetEngineVisible(web, shown))
    {
    }

    /// <param name="tell">Tells the engine whether it shows; false when it is not ready to be told.</param>
    internal WebViewEngine(Control view, Func<bool, bool> tell)
    {
        _view = view;
        _tell = tell;
        view.LayoutUpdated += OnLayoutUpdated;
    }

    /// <summary>The web view is back on screen after it was hidden, or shows for the first time.</summary>
    public event EventHandler? Shown;

    /// <summary>Tells the engine again, even what it was already told: its window may have been hidden without it.</summary>
    public void Refresh()
    {
        _told = null;
        Follow(_view.IsEffectivelyVisible);
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        var shown = _view.IsEffectivelyVisible;
        Follow(shown);
        var appeared = shown && !_wasShown;
        _wasShown = shown;
        if (appeared)
        {
            Shown?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Follow(bool shown)
    {
        if (_told != shown)
        {
            _told = _tell(shown) ? shown : null;
        }
    }
}

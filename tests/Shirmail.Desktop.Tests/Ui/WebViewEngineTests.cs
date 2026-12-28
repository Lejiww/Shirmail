// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>The engine of a web view is told what its control shows, whatever showed or hid it.</summary>
public sealed class WebViewEngineTests
{
    private readonly Border _web = new();
    private readonly Panel _page = new();
    private readonly List<bool> _told = [];
    private bool _ready = true;

    private (Window Window, WebViewEngine Engine) Show()
    {
        _page.Children.Add(_web);
        var engine = new WebViewEngine(_web, shown =>
        {
            if (_ready)
            {
                _told.Add(shown);
            }

            return _ready;
        });
        var window = new Window { Width = 300, Height = 200, Content = new Panel { Children = { _page } } };
        window.Show();
        UiHarness.Settle(20);
        return (window, engine);
    }

    [AvaloniaFact]
    public void Shown_again_after_its_page_the_engine_is_told_although_it_was_refreshed_too_early()
    {
        var (window, engine) = Show();
        Assert.Equal([true], _told);

        // A preview closes: its web view, then the page around it.
        _web.IsVisible = false;
        engine.Refresh();
        _page.IsVisible = false;
        UiHarness.Settle(20);
        Assert.False(_told[^1]);

        // The next one opens: the web view first, refreshed while the page around it is still hidden.
        _web.IsVisible = true;
        engine.Refresh();
        Assert.False(_told[^1]);
        _page.IsVisible = true;
        UiHarness.Settle(20);

        Assert.True(_told[^1]);
        window.Close();
    }

    [AvaloniaFact]
    public void Closed_and_opened_at_once_the_engine_ends_up_shown()
    {
        var (window, engine) = Show();

        // No layout pass in between: the control looks as if it had never been hidden, the engine was told it was.
        _page.IsVisible = false;
        engine.Refresh();
        _page.IsVisible = true;
        UiHarness.Settle(20);

        Assert.Equal([true, false, true], _told);
        window.Close();
    }

    [AvaloniaFact]
    public void An_engine_still_starting_is_told_once_it_is_ready()
    {
        _ready = false;
        var (window, engine) = Show();
        Assert.Empty(_told);

        _ready = true;
        _page.InvalidateMeasure();
        UiHarness.Settle(20);

        Assert.Equal([true], _told);
        window.Close();
    }

    [AvaloniaFact]
    public void Coming_back_on_screen_is_announced_once()
    {
        var (window, engine) = Show();
        var shown = 0;
        engine.Shown += (_, _) => shown++;

        _page.IsVisible = false;
        UiHarness.Settle(20);
        _page.IsVisible = true;
        UiHarness.Settle(20);
        _page.InvalidateMeasure();
        UiHarness.Settle(20);

        Assert.Equal(1, shown);
        window.Close();
    }
}

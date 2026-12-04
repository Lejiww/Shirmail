// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class CleanupView : UserControl
{
    private const double MaxCardWidth = 1000;
    private CleanupViewModel? _page;

    public CleanupView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_page is not null)
        {
            _page.OpenWebRequested -= OnOpenWeb;
        }

        _page = DataContext as CleanupViewModel;
        if (_page is not null)
        {
            _page.OpenWebRequested += OnOpenWeb;
        }
    }

    /// <summary>An unsubscribe page, already confirmed: opened in the browser.</summary>
    private void OnOpenWeb(object? sender, Uri page)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            UiTasks.Observe(launcher.LaunchUriAsync(page));
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        DialogFit.Set(CleanupCard, WidthProperty, DialogFit.Length(availableSize.Width, MaxCardWidth));
        return base.MeasureOverride(availableSize);
    }
}

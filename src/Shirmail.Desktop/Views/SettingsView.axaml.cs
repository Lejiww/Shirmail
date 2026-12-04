// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class SettingsView : UserControl
{
    private SettingsViewModel? _viewModel;

    public SettingsView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.OpenWebRequested -= OnOpenWeb;
        }

        _viewModel = DataContext as SettingsViewModel;
        if (_viewModel is not null)
        {
            _viewModel.OpenWebRequested += OnOpenWeb;
        }
    }

    /// <summary>A fixed project page (the donation page): opened in the browser.</summary>
    private void OnOpenWeb(object? sender, Uri page)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            UiTasks.Observe(launcher.LaunchUriAsync(page));
        }
    }

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);
        ThemeBox.Focus();
    }
}

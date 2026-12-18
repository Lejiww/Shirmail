// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.Views;

/// <summary>An image attachment, with its tools on it. View glue only: the buttons drive the viewer.</summary>
public sealed partial class ImagePreviewView : UserControl
{
    public ImagePreviewView()
    {
        InitializeComponent();
        Viewer.PropertyChanged += (_, e) =>
        {
            if (e.Property == ImageViewer.ZoomProperty)
            {
                ShowZoom();
            }
        };
        Viewer.PropertyChanged += (_, e) =>
        {
            if (e.Property == ImageViewer.SourceProperty && Viewer.Source is not null && IsEffectivelyVisible)
            {
                Viewer.Focus();
            }
        };
    }

    public ImageViewer ImageViewer => Viewer;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Localizer.Current is { } localizer)
        {
            localizer.PropertyChanged += OnLanguageChanged;
        }

        ShowZoom();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Localizer.Current is { } localizer)
        {
            localizer.PropertyChanged -= OnLanguageChanged;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => ShowZoom();

    private void ShowZoom()
    {
        var percent = Math.Round(Viewer.Zoom * 100).ToString("N0", Localizer.Current?.Culture ?? CultureInfo.CurrentCulture);
        ImageZoomText.Text = Localizer.Current?.Format("image.zoom", ("percent", percent)) ?? percent;
    }

    private void OnZoomIn(object? sender, RoutedEventArgs e) => Viewer.ZoomIn();

    private void OnZoomOut(object? sender, RoutedEventArgs e) => Viewer.ZoomOut();

    private void OnActualSize(object? sender, RoutedEventArgs e) => Viewer.ShowActualSize();

    private void OnFit(object? sender, RoutedEventArgs e) => Viewer.Fit();

    private void OnRotate(object? sender, RoutedEventArgs e) => Viewer.RotateClockwise();
}

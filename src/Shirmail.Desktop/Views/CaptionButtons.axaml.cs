// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.Views;

/// <summary>
/// The window buttons of our own title bar. A mouse click is handled by the system through
/// the element roles (on Windows, the maximize button keeps its snap layouts menu); the click handlers
/// serve the keyboard and screen readers. macOS keeps its own buttons, on the left of the bar.
/// </summary>
public sealed partial class CaptionButtons : UserControl
{
    public static readonly DirectProperty<CaptionButtons, bool> IsMaximizedProperty =
        AvaloniaProperty.RegisterDirect<CaptionButtons, bool>(nameof(IsMaximized), c => c.IsMaximized);

    public static readonly DirectProperty<CaptionButtons, string> MaximizeLabelProperty =
        AvaloniaProperty.RegisterDirect<CaptionButtons, string>(nameof(MaximizeLabel), c => c.MaximizeLabel);

    private Window? _window;
    private bool _isMaximized;
    private string _maximizeLabel = string.Empty;

    public CaptionButtons()
    {
        InitializeComponent();
        MinimizeButton.Click += (_, _) => _window?.WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) => ToggleMaximized();
        CloseButton.Click += (_, _) => _window?.Close();
    }

    /// <summary>Drawn on Windows and Linux; macOS shows its own (traffic lights).</summary>
    public bool IsShown { get; } = !OperatingSystem.IsMacOS();

    /// <summary>On Windows, the glyphs of the system icon font, as Windows itself draws them.</summary>
    public bool UsesSystemGlyphs { get; } = OperatingSystem.IsWindows();

    /// <summary>Maximized: the middle button shows the Restore glyph.</summary>
    public bool IsMaximized
    {
        get => _isMaximized;
        private set => SetAndRaise(IsMaximizedProperty, ref _isMaximized, value);
    }

    /// <summary>"Maximize" or "Restore down", for the tooltip and screen readers.</summary>
    public string MaximizeLabel
    {
        get => _maximizeLabel;
        private set => SetAndRaise(MaximizeLabelProperty, ref _maximizeLabel, value);
    }

    internal void ToggleMaximized()
    {
        if (_window is { } window)
        {
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null)
        {
            _window.PropertyChanged += OnWindowPropertyChanged;
        }

        if (Localizer.Current is { } localizer)
        {
            localizer.PropertyChanged += OnLanguageChanged;
        }

        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null)
        {
            _window.PropertyChanged -= OnWindowPropertyChanged;
        }

        if (Localizer.Current is { } localizer)
        {
            localizer.PropertyChanged -= OnLanguageChanged;
        }

        _window = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Update();

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty)
        {
            Update();
        }
    }

    private void Update()
    {
        IsMaximized = _window?.WindowState == WindowState.Maximized;
        MaximizeLabel = Localizer.Current?[IsMaximized ? "window.restore" : "window.maximize"] ?? string.Empty;
    }
}

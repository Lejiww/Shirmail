// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>
/// One of Shirmail's own notifications: a small window without frame, above the other windows, which never takes
/// the focus from the application in use. The pointer resting on it holds it on screen.
/// </summary>
public sealed partial class NotificationPopupWindow : Window
{
    public NotificationPopupWindow()
    {
        InitializeComponent();
    }

    /// <summary>The notification shown.</summary>
    public NotificationPopupViewModel? Popup => DataContext as NotificationPopupViewModel;

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        Popup?.Hold();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Popup?.Release();
    }

    /// <summary>The window fits its text after it opens: the stack is laid out again on its real size.</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && IsVisible)
        {
            SizeChangedOnScreen?.Invoke(this, EventArgs.Empty);
        }
    }

    internal event EventHandler? SizeChangedOnScreen;
}

/// <summary>
/// Shows Shirmail's notifications: a <see cref="NotificationPopupWindow"/> for each, stacked upward from the bottom
/// right corner of the screen's working area (above the taskbar), the newest at the bottom.
/// </summary>
public sealed class NotificationPopupHost : IDisposable
{
    private readonly NotificationPopupsViewModel _popups;
    private readonly Dictionary<NotificationPopupViewModel, NotificationPopupWindow> _windows = [];

    public NotificationPopupHost(NotificationPopupsViewModel popups)
    {
        _popups = popups ?? throw new ArgumentNullException(nameof(popups));
        _popups.HasHost = true;
        _popups.Items.CollectionChanged += OnItemsChanged;
    }

    /// <summary>The windows on screen, oldest first.</summary>
    public IReadOnlyList<NotificationPopupWindow> Windows => [.. _popups.Items.Where(_windows.ContainsKey).Select(p => _windows[p])];

    public void Dispose()
    {
        _popups.Items.CollectionChanged -= OnItemsChanged;
        _popups.HasHost = false;
        foreach (var window in _windows.Values.ToList())
        {
            window.Close();
        }

        _windows.Clear();
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var gone in _windows.Keys.Where(p => !_popups.Items.Contains(p)).ToList())
        {
            _windows[gone].Close();
            _windows.Remove(gone);
        }

        foreach (var popup in _popups.Items.Where(p => !_windows.ContainsKey(p)))
        {
            var window = new NotificationPopupWindow { DataContext = popup, Opacity = 0 };
            window.SizeChangedOnScreen += (_, _) => Layout();
            window.Opened += (_, _) =>
            {
                Layout();
                window.Opacity = 1;
            };
            _windows[popup] = window;
            window.Show();
        }

        Layout();
    }

    // Newest at the bottom right; each older one above it.
    private void Layout()
    {
        var windows = Windows;
        if (windows.Count == 0)
        {
            return;
        }

        var screen = windows[^1].Screens.Primary;
        if (screen is null)
        {
            return;
        }

        var area = screen.WorkingArea;
        var bottom = area.Bottom;
        for (var i = windows.Count - 1; i >= 0; i--)
        {
            var window = windows[i];
            var size = PixelSize.FromSize(window.ClientSize, screen.Scaling);
            if (size.Width <= 0 || size.Height <= 0)
            {
                continue;
            }

            bottom -= size.Height;
            window.Position = new PixelPoint(Math.Max(area.X, area.Right - size.Width), Math.Max(area.Y, bottom));
        }
    }
}

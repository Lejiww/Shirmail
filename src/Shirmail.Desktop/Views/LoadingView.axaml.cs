// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Shirmail.Desktop.Views;

/// <summary>
/// The loading screen of the main window. Shown, it covers everything and its animations run; told to
/// leave, it fades out, lets the pointer through at once, then stops its animations and takes no more place.
/// </summary>
public sealed partial class LoadingView : UserControl
{
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<LoadingView, bool>(nameof(IsActive));

    /// <summary>How long the screen takes to fade out (the transitions of its styles).</summary>
    public static readonly TimeSpan LeaveDuration = TimeSpan.FromMilliseconds(280);

    private IDisposable? _leaving;

    public LoadingView()
    {
        InitializeComponent();
    }

    /// <summary>The application is loading: the screen is shown.</summary>
    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsActiveProperty)
        {
            return;
        }

        _leaving?.Dispose();
        _leaving = null;
        if (change.GetNewValue<bool>())
        {
            LoadingRoot.Classes.Remove("leaving");
            LoadingRoot.Classes.Add("running");
            IsHitTestVisible = true;
            IsVisible = true;
        }
        else if (IsVisible)
        {
            IsHitTestVisible = false;
            LoadingRoot.Classes.Add("leaving");
            _leaving = DispatcherTimer.RunOnce(Rest, LeaveDuration);
        }
    }

    private void Rest()
    {
        _leaving = null;
        IsVisible = false;
        LoadingRoot.Classes.Remove("running");
        LoadingRoot.Classes.Remove("leaving");
    }
}

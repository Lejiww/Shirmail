// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>Settings of one account: a card that shrinks with the window.</summary>
public sealed partial class AccountSettingsView : UserControl
{
    private const double MaxCardWidth = 780;
    private const double MaxPagesHeight = 520;

    /// <summary>Height of the header and the footer around the pages.</summary>
    private const double Chrome = 230;

    public AccountSettingsView() => InitializeComponent();

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        AccountSettingsTabs.Focus();
    }

    /// <summary>The square inside the circle becomes the custom picture (still to be saved).</summary>
    private void OnCropApply(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AccountSettingsViewModel dialog)
        {
            dialog.UseCroppedImage(Cropper.Export());
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        DialogFit.Set(AccountSettingsCard, WidthProperty, DialogFit.Length(availableSize.Width, MaxCardWidth, min: 320));
        DialogFit.Set(AccountSettingsPages, HeightProperty, DialogFit.Length(availableSize.Height, MaxPagesHeight, Chrome, min: 160));
        return base.MeasureOverride(availableSize);
    }
}

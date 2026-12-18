// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class MessageDetailsView : UserControl
{
    private const double MaxCardWidth = 960;
    private const double MaxCardHeight = 760;
    private MessageDetailsViewModel? _page;

    public MessageDetailsView()
    {
        InitializeComponent();
        if (DeviceTraits.IsPhone)
        {
            // Narrow margins; what sits beside a text on a computer goes under it (styles of the "phone" class).
            MessageDetailsCard.Classes.Add("phone");
            DetailsHeader.Margin = new Thickness(16, 4, 16, 6);
            DetailsTabs.Margin = new Thickness(16, 8, 16, 0);
            DetailsTabsLine.Margin = new Thickness(16, 0);
            DetailsBody.Margin = new Thickness(16, 14, 16, 16);
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_page is not null)
        {
            _page.CopyRequested -= OnCopyRequested;
        }

        _page = DataContext as MessageDetailsViewModel;
        if (_page is not null)
        {
            _page.CopyRequested += OnCopyRequested;
        }
    }

    private void OnCopyRequested(object? sender, string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            UiTasks.Observe(clipboard.SetTextAsync(text));
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        DialogFit.Set(MessageDetailsCard, WidthProperty, DialogFit.Length(availableSize.Width, MaxCardWidth));
        DialogFit.Set(MessageDetailsCard, HeightProperty, DialogFit.Length(availableSize.Height, MaxCardHeight));
        return base.MeasureOverride(availableSize);
    }
}

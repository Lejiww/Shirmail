// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class SubscriptionsView : UserControl
{
    private const double MaxCardWidth = 1100;
    private const double MaxCardHeight = 760;
    private SubscriptionsViewModel? _page;

    public SubscriptionsView()
    {
        InitializeComponent();
        SubscriptionSenders.AddHandler(TappedEvent, OnSenderTapped, RoutingStrategies.Bubble);

        // Two quick clicks make a double tap instead of a second tap: each click still toggles.
        SubscriptionSenders.AddHandler(DoubleTappedEvent, OnSenderTapped, RoutingStrategies.Bubble);
        SubscriptionSenders.AddHandler(KeyDownEvent, OnSenderKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>A click anywhere on a list's box checks or unchecks it (the box itself is a small target).</summary>
    private void OnSenderTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<CheckBox>(includeSelf: true) is not null)
        {
            return;
        }

        if ((source as StyledElement)?.DataContext is SubscriptionRowViewModel row)
        {
            row.ToggleCommand.Execute(null);
        }
    }

    /// <summary>Space checks or unchecks the list that has the focus.</summary>
    private void OnSenderKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && _page?.SelectedSender is { } row)
        {
            row.ToggleCommand.Execute(null);
            e.Handled = true;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_page is not null)
        {
            _page.OpenWebRequested -= OnOpenWeb;
        }

        _page = DataContext as SubscriptionsViewModel;
        if (_page is not null)
        {
            _page.OpenWebRequested += OnOpenWeb;
        }
    }

    /// <summary>An unsubscribe page the user chose to open: opened in the browser.</summary>
    private void OnOpenWeb(object? sender, Uri page)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            UiTasks.Observe(launcher.LaunchUriAsync(page));
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        DialogFit.Set(SubscriptionsCard, WidthProperty, DialogFit.Length(availableSize.Width, MaxCardWidth));
        DialogFit.Set(SubscriptionsCard, HeightProperty, DialogFit.Length(availableSize.Height, MaxCardHeight));
        return base.MeasureOverride(availableSize);
    }
}

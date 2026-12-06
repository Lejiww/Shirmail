// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia;
using Avalonia.Interactivity;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class WelcomeView : UserControl, IStepBack
{
    public WelcomeView()
    {
        InitializeComponent();
    }

    /// <summary>Below this width (a phone), the card becomes two full pages: what Shirmail is, then the first account.</summary>
    internal const double PagedWidth = 640;

    private bool _paged;
    private bool _choicesShown;

    /// <summary>On a phone, the page showing the choice of the account (after Next, or directly for another account).</summary>
    public bool IsOnChoices => _paged && _choicesShown;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var paged = e.NewSize.Width < PagedWidth;
        if (paged == _paged)
        {
            return;
        }

        _paged = paged;
        Classes.Set("paged", paged);
        _choicesShown = paged && DataContext is WelcomeViewModel { IsAnotherAccount: true };
        WelcomeColumns.ColumnDefinitions = paged ? new ColumnDefinitions("*") : new ColumnDefinitions("330,*");
        Grid.SetColumn(WelcomeChoices, paged ? 0 : 1);
        // A full-screen page: no card edge, no ring, no accent stripe (they frame a dialog over a window).
        WelcomeAccent.IsVisible = !paged;
        if (paged)
        {
            WelcomeCard.BoxShadow = default;
            WelcomeCard.CornerRadius = default;
            WelcomeFrame.CornerRadius = default;
        }
        else
        {
            // Back to the values of the markup: the dialog's shadow and its rounded frame, from the theme.
            WelcomeCard.Bind(Border.BoxShadowProperty, WelcomeCard.GetResourceObservable("Shadow.Dialog"));
            WelcomeCard.ClearValue(Border.CornerRadiusProperty);
            WelcomeFrame.Bind(Border.CornerRadiusProperty, WelcomeFrame.GetResourceObservable("Radius.Card"));
        }

        WelcomeHero.Padding = paged ? new Thickness(0, 24, 0, 8) : default;
        WelcomeChoicesContent.Margin = paged ? new Thickness(24, 20, 24, 16) : new Thickness(36, 36, 36, 20);
        ShowPage();
    }

    /// <summary>The system's Back on the page of the account: returns to the first page. False elsewhere.</summary>
    public bool GoBack()
    {
        if (!IsOnChoices || DataContext is WelcomeViewModel { IsAnotherAccount: true })
        {
            return false;
        }

        _choicesShown = false;
        ShowPage();
        return true;
    }

    private void ShowPage()
    {
        WelcomeHero.IsVisible = !_paged || !_choicesShown;
        WelcomeChoices.IsVisible = !_paged || _choicesShown;
        WelcomeNextButton.IsVisible = _paged;
        WelcomeBackButton.IsVisible = _paged && DataContext is WelcomeViewModel { IsFirstAccount: true };
        if (_paged)
        {
            (_choicesShown ? (Control)WelcomeGoogleButton : WelcomeNextButton).Focus();
        }
    }

    private void OnNextClick(object? sender, RoutedEventArgs e)
    {
        _choicesShown = true;
        ShowPage();
    }

    private void OnBackClick(object? sender, RoutedEventArgs e) => GoBack();

    // The keyboard starts on the first provider: Tab and Enter add an account without the mouse.
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        WelcomeGoogleButton.Focus();
    }
}

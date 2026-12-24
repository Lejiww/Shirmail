// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>Settings of one account: a card that shrinks with the window.</summary>
public sealed partial class AccountSettingsView : UserControl, IStepBack
{
    private bool _paged;
    private bool _tabShown;
    private AccountSettingsViewModel? _dialog;

    private const double MaxCardWidth = 780;
    private const double MaxPagesHeight = 520;

    /// <summary>Height of the header and the footer around the pages.</summary>
    private const double Chrome = 230;

    public AccountSettingsView() => InitializeComponent();

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (!_paged)
        {
            AccountSettingsTabs.Focus();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_dialog is not null)
        {
            _dialog.PropertyChanged -= OnDialogChanged;
        }

        _dialog = DataContext as AccountSettingsViewModel;
        if (_dialog is not null)
        {
            _dialog.PropertyChanged += OnDialogChanged;
        }
    }

    /// <summary>Servers that refuse: their answer is under the fields, often out of sight. The page goes to it.</summary>
    private void OnDialogChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AccountSettingsViewModel.TestFailed) || _dialog is not { TestFailed: true })
        {
            return;
        }

        Dispatcher.UIThread.Post(ShowFailure, DispatcherPriority.Background);
    }

    private void ShowFailure()
    {
        if (_dialog is not { TestFailed: true, IsConnection: true })
        {
            return;
        }

        if (_paged && !_tabShown)
        {
            _tabShown = true;
            ShowStep();
            UpdateLayout();
        }

        // The certificate to check, when there is one: it is what the user can answer.
        Control answer = _dialog.HasCertificatePrompts ? AccountCertificatePrompts : TestResultPanel;
        answer.BringIntoView();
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
        if (!_paged)
        {
            DialogFit.Set(AccountSettingsPages, HeightProperty, DialogFit.Length(availableSize.Height, MaxPagesHeight, Chrome, min: 160));
        }

        return base.MeasureOverride(availableSize);
    }

    /// <summary>
    /// Narrow (a phone): one column. The sections are a list; a tap opens the section as a page, Back returns
    /// to the list. Wide: the sections beside the chosen one.
    /// </summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var paged = e.NewSize.Width < WelcomeView.PagedWidth;
        if (paged == _paged)
        {
            return;
        }

        _paged = paged;
        AccountSettingsTabs.Classes.Set("paged", paged);
        PictureChoices.Classes.Set("paged", paged);
        // A title and its button side by side leave a single long word no room on a phone: the button goes below.
        foreach (var (header, button) in new (Grid, Control)[] { (SmimeIdentitiesHeader, SmimeImportButton), (SmimeRecipientsHeader, SmimeAddRecipient) })
        {
            Grid.SetRow(button, paged ? 1 : 0);
            Grid.SetColumn(button, paged ? 0 : 1);
            if (paged)
            {
                button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
                button.Margin = new Thickness(0, 8, 0, 0);
            }
            else
            {
                button.ClearValue(HorizontalAlignmentProperty);
                button.ClearValue(MarginProperty);
            }

            Grid.SetColumnSpan(header.Children[0], paged ? 2 : 1);
        }

        AccountSettingsColumns.ColumnDefinitions = paged ? new ColumnDefinitions("*") : new ColumnDefinitions("200,*");
        Grid.SetColumn(AccountSettingsPages, paged ? 0 : 1);
        AccountSettingsHeader.Margin = paged ? new Thickness(16, 8, 12, 14) : new Thickness(28, 22, 16, 18);
        AccountSettingsTabs.Margin = paged ? new Thickness(8, 8, 8, 8) : new Thickness(14, 16, 8, 16);
        AccountSettingsPagesContent.Margin = paged ? new Thickness(16, 16, 16, 24) : new Thickness(12, 20, 28, 24);
        AccountSettingsFooter.Margin = paged ? new Thickness(16, 10, 16, 12) : new Thickness(28, 14, 28, 20);
        // Beside the buttons, a phone leaves the state of the page a few letters: it goes above them.
        Grid.SetColumnSpan(AccountSettingsState, paged ? 2 : 1);
        Grid.SetRow(AccountSettingsButtons, paged ? 1 : 0);
        Grid.SetColumn(AccountSettingsButtons, paged ? 0 : 1);
        Grid.SetColumnSpan(AccountSettingsButtons, paged ? 2 : 1);
        AccountSettingsStatus.Margin = AccountSettingsUnsaved.Margin = paged ? new Thickness(0, 0, 0, 10) : new Thickness(0, 0, 12, 0);
        AccountSettingsDot.Margin = paged ? new Thickness(0, 0, 8, 10) : new Thickness(0, 0, 8, 0);
        if (paged)
        {
            AccountSettingsPages.Height = double.NaN;
            // A long address stays on one line, cut with an ellipsis, rather than breaking mid-word.
            AccountSettingsTitle.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        }
        else
        {
            AccountSettingsTitle.ClearValue(TextBlock.TextWrappingProperty);
        }

        // The user name above the password: side by side, both would be cut on a phone.
        CredentialsGrid.ColumnDefinitions = paged ? new ColumnDefinitions("*") : new ColumnDefinitions("*,12,*");
        CredentialsGrid.RowDefinitions = paged ? new RowDefinitions("Auto,Auto") : new RowDefinitions("Auto");
        Grid.SetColumn(PasswordColumn, paged ? 0 : 2);
        Grid.SetRow(PasswordColumn, paged ? 1 : 0);
        PasswordColumn.Margin = paged ? new Thickness(0, 12, 0, 0) : default;
        PlaceGroupAction(ManageSubscriptionsButton, paged);
        PlaceGroupAction(RemoveAccountButton, paged);
        ShowStep();
    }

    /// <summary>
    /// The button of a group (its icon, its text, its button): beside the text when the card is wide, under it on a
    /// phone, where the text would otherwise be left a column of a few letters.
    /// </summary>
    private static void PlaceGroupAction(Button action, bool under)
    {
        if (action.Parent is not Grid group)
        {
            return;
        }

        group.RowDefinitions = under ? new RowDefinitions("Auto,Auto") : new RowDefinitions("Auto");
        Grid.SetRow(action, under ? 1 : 0);
        Grid.SetColumn(action, under ? 1 : 2);
        action.HorizontalAlignment = under ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Stretch;
        action.Margin = under ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
    }

    private void ShowStep()
    {
        AccountSettingsTabs.IsVisible = !_paged || !_tabShown;
        AccountSettingsPages.IsVisible = !_paged || _tabShown;
    }

    private void OnTabTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (_paged && e.Source is Visual source
            && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<ListBoxItem>(source, includeSelf: true) is not null)
        {
            _tabShown = true;
            ShowStep();
            AccountSettingsPages.Offset = default;
        }
    }

    /// <summary>The system's Back on a section: returns to the list of sections. False elsewhere.</summary>
    public bool GoBack()
    {
        if (!_paged || !_tabShown)
        {
            return false;
        }

        _tabShown = false;
        ShowStep();
        return true;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class FolderDialogView : UserControl
{
    public FolderDialogView()
    {
        InitializeComponent();
    }

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);

        // Typing starts at once: in the name, its text selected for a rename; in the list of places for a move.
        if (DataContext is FolderDialogViewModel { ShowsName: true })
        {
            FolderNameBox.Focus();
            FolderNameBox.SelectAll();
        }
        else
        {
            FolderPlaces.Focus();
        }
    }
}

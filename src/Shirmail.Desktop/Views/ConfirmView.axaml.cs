// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;

namespace Shirmail.Desktop.Views;

public sealed partial class ConfirmView : UserControl
{
    public ConfirmView()
    {
        InitializeComponent();
    }

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);
        // The safe answer has the focus: Enter never confirms a destructive action by accident.
        ConfirmCancelButton.Focus();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class SettingsWindow : Window
{
    private bool _closedByModel;

    public SettingsWindow()
    {
        InitializeComponent();
    }

    internal void CloseFromModel()
    {
        _closedByModel = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        // Closed with the window button: the shell forgets the settings.
        if (!_closedByModel && DataContext is SettingsViewModel settings)
        {
            settings.CloseCommand.Execute(null);
        }

        base.OnClosed(e);
    }
}

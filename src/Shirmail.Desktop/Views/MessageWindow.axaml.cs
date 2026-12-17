// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class MessageWindow : Window
{
    private bool _closedByModel;

    public MessageWindow()
    {
        InitializeComponent();
        Shortcuts.ShortcutInput.Attach(this, () => (DataContext as MessageWindowViewModel)?.Shortcuts, () => DataContext,
            scope => scope == Shortcuts.ShortcutScope.MessageWindow);
    }

    internal void CloseFromModel()
    {
        _closedByModel = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        // Closed by the user: let the shell forget the window.
        if (!_closedByModel && DataContext is MessageWindowViewModel model)
        {
            model.CloseCommand.Execute(null);
        }

        base.OnClosed(e);
    }
}

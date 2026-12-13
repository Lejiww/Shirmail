// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;

namespace Shirmail.Desktop.Views;

public sealed partial class StacksView : UserControl
{
    public StacksView()
    {
        InitializeComponent();

        // A grouping or a scope picked in the menu closes it, as a menu item would.
        GroupingBox.SelectionChanged += (_, e) => CloseMenu(e);
        ScopeBox.SelectionChanged += (_, e) => CloseMenu(e);
    }

    private void CloseMenu(SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.RemovedItems.Count > 0)
        {
            GroupingChip.Flyout?.Hide();
        }
    }
}

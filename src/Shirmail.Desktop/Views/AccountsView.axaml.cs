// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;

namespace Shirmail.Desktop.Views;

/// <summary>The "Accounts" page. View glue only.</summary>
public sealed partial class AccountsView : UserControl
{
    public AccountsView()
    {
        InitializeComponent();
    }

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);
        AccountsPageList.Focus();
    }
}

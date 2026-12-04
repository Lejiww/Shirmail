// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Shirmail.Desktop.Views;

public sealed partial class TriageView : UserControl
{
    public TriageView()
    {
        InitializeComponent();
    }

    /// <summary>The keys go to the triage at once.</summary>
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Focus();
    }
}

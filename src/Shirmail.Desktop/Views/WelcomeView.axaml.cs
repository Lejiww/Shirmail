// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Shirmail.Desktop.Views;

public sealed partial class WelcomeView : UserControl
{
    public WelcomeView()
    {
        InitializeComponent();
    }

    // The keyboard starts on the first provider: Tab and Enter add an account without the mouse.
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        WelcomeGoogleButton.Focus();
    }
}

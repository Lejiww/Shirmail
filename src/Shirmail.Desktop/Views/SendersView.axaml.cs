// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;

namespace Shirmail.Desktop.Views;

public sealed partial class SendersView : UserControl
{
    public SendersView()
    {
        InitializeComponent();
    }

    private bool _narrow;

    /// <summary>
    /// Narrow (a phone): the field takes the whole line and "Add" goes under it; side by side, the example in the
    /// field was cut in the middle of a word.
    /// </summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var narrow = e.NewSize.Width < WelcomeView.PagedWidth;
        if (narrow == _narrow)
        {
            return;
        }

        _narrow = narrow;
        var side = narrow ? 16 : 28;
        SendersHeader.Margin = narrow ? new Thickness(side, 4, side, 6) : new Thickness(side, 22, 18, 6);
        SendersTabs.Margin = new Thickness(side, 10, side, 0);
        SendersDivider.Margin = new Thickness(side, 0);
        SendersTools.Margin = new Thickness(side, 14, side, 10);
        SendersBody.Margin = new Thickness(side, 0);
        AddSenderRow.RowDefinitions = narrow ? new RowDefinitions("Auto,Auto") : new RowDefinitions("Auto");
        Grid.SetColumnSpan(NewSenderBox, narrow ? 2 : 1);
        Grid.SetRow(AddSenderButton, narrow ? 1 : 0);
        Grid.SetColumn(AddSenderButton, narrow ? 0 : 1);
        AddSenderButton.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(10, 0, 0, 0);
    }
}

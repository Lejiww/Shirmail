// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Views;

public sealed partial class ScheduleSendView : UserControl
{
    public ScheduleSendView()
    {
        InitializeComponent();
        if (DeviceTraits.IsPhone)
        {
            // Narrow margins, and one under the other what sits side by side on a computer.
            ScheduleCard.Classes.Add("phone");
            ScheduleBody.Margin = new Thickness(18, 20, 18, 16);
            ScheduleButtons.Margin = new Thickness(18, 12, 18, 16);
            CustomTimeFields.ColumnDefinitions = new ColumnDefinitions("*");
            CustomTimeFields.RowDefinitions = new RowDefinitions("Auto,12,Auto");
            Grid.SetColumn(CustomTimeOfDay, 0);
            Grid.SetRow(CustomTimeOfDay, 2);
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class RulesView : UserControl, IStepBack
{
    public RulesView()
    {
        InitializeComponent();
        if (DeviceTraits.IsPhone)
        {
            ArrangeForPhone();
        }
    }

    /// <summary>Back on a phone: from a rule or the journal to the list of rules, then out of the page.</summary>
    public bool GoBack() => DeviceTraits.IsPhone && DataContext is RulesViewModel rules && rules.LeaveDetail();

    /// <summary>
    /// On a phone, one thing at a time over the whole width: the list of rules, then the rule chosen (or the
    /// journal) as a page of its own. A condition and an action stack their fields, and the state of the
    /// rule goes under its buttons.
    /// </summary>
    private void ArrangeForPhone()
    {
        RulesCard.Classes.Add("phone");
        RulesHeader.Margin = new Thickness(16, 4, 16, 6);
        RulesBody.ColumnDefinitions = new ColumnDefinitions("*");
        RulesBody.Margin = new Thickness(16, 8, 16, 12);
        RulesBody.MinHeight = 0;
        RulesBody.MaxHeight = double.PositiveInfinity;
        RuleListPane.Margin = default;
        foreach (var pane in new Control[] { RuleEditor, RuleJournalPane })
        {
            Grid.SetColumn(pane, 0);
            pane.Margin = default;
        }

        DataTemplates.Insert(0, (IDataTemplate)Resources["PhoneCondition"]!);
        DataTemplates.Insert(0, (IDataTemplate)Resources["PhoneStep"]!);

        RuleEditorBar.RowDefinitions = new RowDefinitions("Auto,Auto");
        Grid.SetRow(RuleStatus, 1);
        Grid.SetColumn(RuleStatus, 0);
        Grid.SetColumnSpan(RuleStatus, 6);
        RuleStatus.Margin = new Thickness(2, 8, 2, 0);
        RuleSave.MinWidth = 0;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class TriageView : UserControl
{
    public TriageView()
    {
        InitializeComponent();
        if (DeviceTraits.IsPhone)
        {
            ArrangeForPhone();
        }
    }

    /// <summary>
    /// On a phone: no keys to learn (a finger has none), the date under the sender instead of beside it, a
    /// progress bar as wide as the screen, and the decisions as a grid of large buttons, three by row.
    /// </summary>
    private void ArrangeForPhone()
    {
        TriageLayout.Margin = new Thickness(16, 4, 16, 16);
        Grid.SetColumn(TriageDate, 0);
        Grid.SetRow(TriageDate, 1);
        TriageDate.Margin = new Thickness(0, 2, 0, 0);

        TriageTrack.Width = double.NaN;
        TriageTrack.HorizontalAlignment = HorizontalAlignment.Stretch;
        TriageTrack.Margin = new Thickness(0, 10, 0, 14);
        TriageTrack.SizeChanged += (_, _) => UpdateFill();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is TriageViewModel triage)
            {
                triage.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(TriageViewModel.ProgressRatio))
                    {
                        UpdateFill();
                    }
                };
            }

            UpdateFill();
        };

        var decisions = new UniformGrid { Columns = 3 };
        foreach (var item in TriageDecisions.Children.OfType<StackPanel>().ToList())
        {
            TriageDecisions.Children.Remove(item);
            item.Margin = new Thickness(4);
            foreach (var key in item.Children.OfType<Border>().Where(b => b.Classes.Contains("key")).ToList())
            {
                item.Children.Remove(key);
            }

            foreach (var button in item.Children.OfType<Button>())
            {
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.MinWidth = 0;
                button.MinHeight = 72;
            }

            decisions.Children.Add(item);
        }

        var parent = (Panel)TriageDecisions.Parent!;
        parent.Children[parent.Children.IndexOf(TriageDecisions)] = decisions;
    }

    private void UpdateFill()
    {
        var ratio = (DataContext as TriageViewModel)?.ProgressRatio ?? 0;
        // Above the binding of the desktop, which measures against a fixed width.
        TriageFill.SetValue(WidthProperty, Math.Max(4, TriageTrack.Bounds.Width * Math.Clamp(ratio, 0, 1)), Avalonia.Data.BindingPriority.Animation);
    }

    /// <summary>The keys go to the triage at once.</summary>
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Focus();
    }
}

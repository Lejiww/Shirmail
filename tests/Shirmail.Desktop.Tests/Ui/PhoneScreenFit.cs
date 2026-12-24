// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// What does not fit a narrow screen: a text, a button or a field that runs out of the window or of the frame that
/// clips it, a text drawn larger than the room it was given, and a text against the button on its right.
/// </summary>
internal static class PhoneScreenFit
{
    /// <summary>
    /// Every control of <paramref name="page"/> that is cut or runs out of the screen of <paramref name="window"/>, described.
    /// <paramref name="userTexts"/> are texts the user wrote (names): they may end with an ellipsis.
    /// </summary>
    public static List<string> Problems(TopLevel window, Visual page, params string[] userTexts)
    {
        var problems = new List<string>();
        var width = window.Bounds.Width;
        foreach (var control in page.GetVisualDescendants().OfType<Control>())
        {
            if (!control.IsEffectivelyVisible || control.Bounds.Width <= 0 || control.Bounds.Height <= 0
                || control is not (TextBlock or Button or ComboBox or TextBox or ToggleSwitch or CheckBox or RadioButton or Slider or ListBoxItem or NumericUpDown)
                || ScrollsSideways(control)
                // The track of a slider: transparent areas taking a press, rounded by a pixel inside the slider.
                || control is RepeatButton && control.FindAncestorOfType<Track>() is not null
                || control.TranslatePoint(default, window) is not { } at)
            {
                continue;
            }

            var name = Describe(control);
            if (at.X < -0.5 || at.X + control.Bounds.Width > width + 0.5)
            {
                problems.Add($"{name}: out of the screen ({at.X:0}..{at.X + control.Bounds.Width:0} of {width:0})");
                continue;
            }

            if (ClippedBy(control) is { } frame)
            {
                problems.Add($"{name}: cut by {Describe(frame.By)} ({frame.Detail})");
                continue;
            }

            if (control is TextBlock text && !text.Classes.Contains("icon") && !string.IsNullOrEmpty(text.Text))
            {
                var layout = text.TextLayout;
                var room = text.Bounds.Width - text.Padding.Left - text.Padding.Right;
                if (layout.Width > room + 1)
                {
                    problems.Add($"{name}: text wider than its room ({layout.Width:0} in {room:0})");
                }
                else if (layout.Height > text.Bounds.Height + 1.5)
                {
                    problems.Add($"{name}: text taller than its room ({layout.Height:0} in {text.Bounds.Height:0})");
                }
                else if (text.TextTrimming != TextTrimming.None && layout.TextLines.Any(line => line.HasCollapsed) && !MayBeShortened(text) && !userTexts.Contains(text.Text))
                {
                    problems.Add($"{name}: shortened with an ellipsis");
                }
            }
        }

        problems.AddRange(Tight(window, page));
        problems.AddRange(CutExamples(window, page));
        return problems;
    }

    /// <summary>The least room between a text and the framed button on its right.</summary>
    private const double LeastGap = 8;

    /// <summary>Texts of <paramref name="page"/> that touch, or nearly, the framed button on their right, described.</summary>
    private static IEnumerable<string> Tight(TopLevel window, Visual page)
    {
        // An icon without a frame keeps its own room around it.
        var buttons = page.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && b.Bounds.Height > 0 && (b.Classes.Contains("outline") || b.Classes.Contains("primary")))
            .Select(b => (Button: b, At: b.TranslatePoint(default, window)))
            .Where(b => b.At is not null)
            .Select(b => (b.Button, Area: new Rect(b.At!.Value, b.Button.Bounds.Size)))
            .ToList();
        foreach (var text in page.GetVisualDescendants().OfType<TextBlock>())
        {
            if (!text.IsEffectivelyVisible || text.Bounds.Width <= 0 || text.Bounds.Height <= 0 || string.IsNullOrWhiteSpace(text.Text)
                || text.Classes.Contains("icon") || text.FindAncestorOfType<Button>() is not null || text.FindAncestorOfType<TextBox>() is not null || text.TranslatePoint(default, window) is not { } at)
            {
                continue;
            }

            // A text cut short or on several lines may fill all the room it was given.
            var lines = text.TextLayout.TextLines;
            var filled = lines.Count > 1 || lines.Any(line => line.HasCollapsed);
            var end = at.X + (filled ? text.Bounds.Width : Math.Min(text.Bounds.Width, text.TextLayout.Width + text.Padding.Left + text.Padding.Right));
            foreach (var (button, area) in buttons)
            {
                if (area.Left > at.X && area.Left - end < LeastGap && area.Top < at.Y + text.Bounds.Height && area.Bottom > at.Y)
                {
                    yield return $"{Describe(text)}: {area.Left - end:0} px from {Describe(button)}";
                }
            }
        }
    }

    /// <summary>
    /// The examples shown in the empty fields of <paramref name="page"/> that the field cuts, described. One that ends
    /// with an ellipsis is accepted with large letters only.
    /// </summary>
    private static IEnumerable<string> CutExamples(TopLevel window, Visual page)
    {
        var largeText = window.TryFindResource("FontSize.Body", out var size) && size is > 14d;
        foreach (var field in page.GetVisualDescendants().OfType<TextBox>().Where(f => f.IsEffectivelyVisible && f.Bounds.Width > 0))
        {
            if (field.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "PART_Placeholder" && t.IsEffectivelyVisible) is not { } example
                || example.FindAncestorOfType<ScrollViewer>() is not { } room)
            {
                continue;
            }

            if (example.TextLayout.Width > room.Bounds.Width + 1)
            {
                yield return $"{Describe(example)}: example cut by its field ({example.TextLayout.Width:0} in {room.Bounds.Width:0})";
            }
            else if (!largeText && example.TextLayout.TextLines.Any(line => line.HasCollapsed))
            {
                yield return $"{Describe(example)}: example shortened with an ellipsis";
            }
        }
    }

    /// <summary>Texts of <paramref name="page"/> drawn over one another, described.</summary>
    public static List<string> Overlaps(TopLevel window, Visual page)
    {
        var texts = page.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0 && t.Bounds.Height > 0 && !string.IsNullOrWhiteSpace(t.Text) && !t.Classes.Contains("icon"))
            .Select(t => (Text: t, At: t.TranslatePoint(default, window)))
            .Where(t => t.At is not null)
            .Select(t => (t.Text, Area: new Rect(t.At!.Value, new Size(Math.Min(t.Text.Bounds.Width, t.Text.TextLayout.Width + t.Text.Padding.Left + t.Text.Padding.Right), t.Text.Bounds.Height))))
            .ToList();
        var problems = new List<string>();
        for (var i = 0; i < texts.Count; i++)
        {
            for (var j = i + 1; j < texts.Count; j++)
            {
                var common = texts[i].Area.Intersect(texts[j].Area);
                if (common.Width > 2 && common.Height > 2)
                {
                    problems.Add($"{Describe(texts[i].Text)} overlaps {Describe(texts[j].Text)}");
                }
            }
        }

        return problems;
    }

    /// <summary>The window grows until its pages show all they hold: one capture then shows a whole page.</summary>
    public static void ShowWhole(Window window, double maximum = 7000)
    {
        for (var pass = 0; pass < 4; pass++)
        {
            UiHarness.Pump();
            var hidden = window.GetVisualDescendants().OfType<ScrollViewer>()
                .Where(s => s.IsEffectivelyVisible && s.Bounds.Height > 0 && s.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                .Select(s => s.Extent.Height - s.Viewport.Height)
                .DefaultIfEmpty(0)
                .Max();
            if (hidden <= 0.5 || window.Height >= maximum)
            {
                return;
            }

            window.Height = Math.Min(maximum, window.Height + Math.Ceiling(hidden));
        }
    }

    /// <summary>
    /// What the user wrote or chose may end with an ellipsis (an address, a name, the value shown by a list), and
    /// so may the example of a notification, cut as the system cuts it; a text of the application may not.
    /// </summary>
    private static bool MayBeShortened(TextBlock text) =>
        text.Text!.Contains('@', StringComparison.Ordinal)
        || text.Name == "PART_Placeholder" // see CutExamples
        || text.Classes.Contains("toastBody")
        || text.DataContext is Shirmail.Desktop.ViewModels.AccountSettingsItemViewModel or Shirmail.Desktop.ViewModels.AccountItemViewModel
        || text.GetVisualAncestors().Any(a => a is ComboBox);

    private static bool ScrollsSideways(Control control) =>
        control.GetVisualAncestors().OfType<ScrollViewer>().Any(s =>
            s.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled && s.Extent.Width > s.Viewport.Width + 0.5);

    private static (Control By, string Detail)? ClippedBy(Control control)
    {
        foreach (var ancestor in control.GetVisualAncestors().OfType<Control>())
        {
            if (ancestor is TopLevel)
            {
                break;
            }

            if (!(ancestor.ClipToBounds || ancestor is ScrollContentPresenter) || control.TranslatePoint(default, ancestor) is not { } at)
            {
                continue;
            }

            if (at.X < -0.5 || at.X + control.Bounds.Width > ancestor.Bounds.Width + 0.5)
            {
                return (ancestor, $"{at.X:0}..{at.X + control.Bounds.Width:0} in {ancestor.Bounds.Width:0}");
            }
        }

        return null;
    }

    private static string Describe(Control control)
    {
        var label = control switch
        {
            TextBlock text => text.Text,
            ContentControl { Content: string content } => content,
            _ => Avalonia.Automation.AutomationProperties.GetName(control),
        };
        label = string.IsNullOrWhiteSpace(label)
            ? control.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => !t.Classes.Contains("icon") && !string.IsNullOrWhiteSpace(t.Text))?.Text
            : label;
        label = (label ?? string.Empty).ReplaceLineEndings(" ");
        var owner = control.Name ?? control.GetVisualAncestors().OfType<Control>().FirstOrDefault(a => a.Name is not null)?.Name;
        return $"{control.GetType().Name} « {(label.Length > 60 ? label[..60] + "…" : label)} » [{owner}]";
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// Lays the recipient chips out in lines, like a wrap panel, and gives the last child (the text being typed)
/// the rest of its line, or a whole new line when less than its minimum width is left.
/// </summary>
public sealed class RecipientWrapPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 10_000 : availableSize.Width;
        var (lines, _) = Arrange(width, measure: true);
        return new Size(double.IsInfinity(availableSize.Width) ? lines.Max(l => l.Used) : width, lines.Sum(l => l.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (_, places) = Arrange(finalSize.Width, measure: false);
        foreach (var (child, rect) in places)
        {
            child.Arrange(rect);
        }

        return finalSize;
    }

    private (List<(double Used, double Height)> Lines, List<(Control Child, Rect Rect)> Places) Arrange(double width, bool measure)
    {
        var lines = new List<(double Used, double Height)>();
        var places = new List<(Control Child, Rect Rect)>();
        var row = new List<(Control Child, double Width, double Height)>();
        double x = 0, y = 0, height = 0;

        void EndLine()
        {
            foreach (var (child, w, h) in row)
            {
                places.Add((child, new Rect(RowX(row, child), y + ((height - h) / 2), w, h)));
            }

            lines.Add((x, height));
            y += height;
            x = 0;
            height = 0;
            row.Clear();
        }

        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (!child.IsVisible)
            {
                continue;
            }

            var last = i == Children.Count - 1;
            if (measure)
            {
                child.Measure(new Size(width, double.PositiveInfinity));
            }

            var size = child.DesiredSize;
            var childWidth = Math.Min(size.Width, width);
            if (last)
            {
                // The text takes what is left of the line, or a line of its own.
                var minimum = Math.Max(child.MinWidth, 1);
                if (width - x < minimum && row.Count > 0)
                {
                    EndLine();
                }

                childWidth = width - x;
                if (measure)
                {
                    child.Measure(new Size(childWidth, double.PositiveInfinity));
                    size = child.DesiredSize;
                }
            }
            else if (x + childWidth > width && row.Count > 0)
            {
                EndLine();
            }

            row.Add((child, childWidth, size.Height));
            x += childWidth;
            height = Math.Max(height, size.Height);
        }

        if (row.Count > 0 || lines.Count == 0)
        {
            EndLine();
        }

        return (lines, places);
    }

    private static double RowX(List<(Control Child, double Width, double Height)> row, Control child)
    {
        double x = 0;
        foreach (var (c, w, _) in row)
        {
            if (ReferenceEquals(c, child))
            {
                break;
            }

            x += w;
        }

        return x;
    }
}

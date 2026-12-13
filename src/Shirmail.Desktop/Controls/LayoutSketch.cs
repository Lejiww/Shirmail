// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// A small drawing of a mail layout (Settings, Appearance): navigation, list and message, in the colours of the theme.
/// </summary>
public sealed class LayoutSketch : Control
{
    public static readonly StyledProperty<MailLayout> LayoutProperty =
        AvaloniaProperty.Register<LayoutSketch, MailLayout>(nameof(Layout));

    static LayoutSketch() => AffectsRender<LayoutSketch>(LayoutProperty);

    public LayoutSketch() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public MailLayout Layout
    {
        get => GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(118, 70);

    public override void Render(DrawingContext context)
    {
        var app = Brush("Brush.Surface.App");
        var nav = Brush("Brush.Surface.Sidebar");
        var card = Brush("Brush.Surface.Card");
        var line = Brush("Brush.Border");
        var strong = Brush("Brush.Icon.Empty");
        var accent = Brush("Brush.Primary") is ISolidColorBrush primary ? new SolidColorBrush(primary.Color, 0.45) : line;
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(app, null, bounds, 5, 5);

        var inner = bounds.Deflate(5);
        var navRect = new Rect(inner.X, inner.Y, inner.Width * 0.16, inner.Height);
        context.DrawRectangle(nav, null, navRect, 3, 3);
        var content = new Rect(navRect.Right + 3, inner.Y, inner.Right - navRect.Right - 3, inner.Height);

        switch (Layout)
        {
            case MailLayout.ReadingBelow:
            {
                var list = new Rect(content.X, content.Y, content.Width, content.Height * 0.42);
                List(context, card, line, accent, list, 3);
                Message(context, card, line, strong, new Rect(content.X, list.Bottom + 3, content.Width, content.Bottom - list.Bottom - 3));
                break;
            }

            case MailLayout.ListOnly:
                List(context, card, line, accent, content, 8);
                break;

            case MailLayout.Table:
                context.DrawRectangle(card, null, content, 3, 3);
                for (var i = 0; i < 9; i++)
                {
                    var y = content.Y + 5 + (i * 7);
                    var brush = i == 0 ? strong : i == 2 ? accent : line;
                    context.DrawRectangle(brush, null, new Rect(content.X + 4, y, content.Width * 0.28, 3), 1, 1);
                    context.DrawRectangle(brush, null, new Rect(content.X + 8 + (content.Width * 0.28), y, content.Width * 0.5, 3), 1, 1);
                    context.DrawRectangle(brush, null, new Rect(content.Right - 4 - (content.Width * 0.12), y, content.Width * 0.12, 3), 1, 1);
                }

                break;

            default:
            {
                var list = new Rect(content.X, content.Y, content.Width * 0.38, content.Height);
                List(context, card, line, accent, list, 6);
                Message(context, card, line, strong, new Rect(list.Right + 3, content.Y, content.Right - list.Right - 3, content.Height));
                break;
            }
        }
    }

    private static void List(DrawingContext context, IBrush card, IBrush line, IBrush accent, Rect area, int rows)
    {
        context.DrawRectangle(card, null, area, 3, 3);
        var step = (area.Height - 8) / rows;
        for (var i = 0; i < rows; i++)
        {
            context.DrawRectangle(i == 1 ? accent : line, null, new Rect(area.X + 4, area.Y + 4 + (i * step), area.Width - 8, Math.Min(5, step - 2)), 2, 2);
        }
    }

    private static void Message(DrawingContext context, IBrush card, IBrush line, IBrush strong, Rect area)
    {
        context.DrawRectangle(card, null, area, 3, 3);
        context.DrawRectangle(strong, null, new Rect(area.X + 6, area.Y + 6, area.Width * 0.6, 6), 2, 2);
        for (var i = 0; i < 4 && area.Y + 18 + (i * 7) < area.Bottom - 4; i++)
        {
            context.DrawRectangle(line, null, new Rect(area.X + 6, area.Y + 18 + (i * 7), (area.Width - 12) * (i == 3 ? 0.6 : 1), 4), 2, 2);
        }
    }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;
}

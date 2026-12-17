// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Controls;

/// <summary>
/// A text that can be selected, whose web and mail addresses are underlined: a click on one (not the end of a
/// selection) hands its address to <see cref="LinkCommand"/>, which asks before opening it.
/// </summary>
public class LinkTextBlock : SelectableTextBlock
{
    public static readonly StyledProperty<string?> LinkedTextProperty =
        AvaloniaProperty.Register<LinkTextBlock, string?>(nameof(LinkedText));

    public static readonly StyledProperty<ICommand?> LinkCommandProperty =
        AvaloniaProperty.Register<LinkTextBlock, ICommand?>(nameof(LinkCommand));

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private IReadOnlyList<TextLink> _links = [];

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    /// <summary>The text shown, its addresses as links.</summary>
    public string? LinkedText
    {
        get => GetValue(LinkedTextProperty);
        set => SetValue(LinkedTextProperty, value);
    }

    /// <summary>Receives the address of the link clicked (http, https or mailto).</summary>
    public ICommand? LinkCommand
    {
        get => GetValue(LinkCommandProperty);
        set => SetValue(LinkCommandProperty, value);
    }

    /// <summary>The links of the text shown, in order.</summary>
    public IReadOnlyList<TextLink> Links => _links;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LinkedTextProperty)
        {
            var text = LinkedText ?? string.Empty;
            _links = TextLinks.Find(text);
            Fill(this, text, _links);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Cursor = LinkAt(this, _links, e.GetPosition(this)) is null ? Cursor.Default : HandCursor;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left && SelectionStart == SelectionEnd
            && LinkAt(this, _links, e.GetPosition(this)) is { } link && LinkCommand is { } command && command.CanExecute(link.Address))
        {
            command.Execute(link.Address);
        }
    }

    /// <summary>Shows <paramref name="text"/> in <paramref name="block"/>, its links underlined in the link colour.</summary>
    internal static void Fill(SelectableTextBlock block, string text, IReadOnlyList<TextLink> links)
    {
        block.Inlines?.Clear();
        if (links.Count == 0)
        {
            block.Text = text;
            return;
        }

        block.Text = null;
        var inlines = block.Inlines ??= [];
        var from = 0;
        foreach (var link in links)
        {
            if (link.Start > from)
            {
                inlines.Add(new Run(text[from..link.Start]));
            }

            var run = new Run(text.Substring(link.Start, link.Length)) { TextDecorations = Avalonia.Media.TextDecorations.Underline };
            run.Bind(TextElement.ForegroundProperty, block.GetResourceObservable("Brush.Text.Link"));
            inlines.Add(run);
            from = link.Start + link.Length;
        }

        if (from < text.Length)
        {
            inlines.Add(new Run(text[from..]));
        }
    }

    /// <summary>The link under a point of a text block, or null.</summary>
    internal static TextLink? LinkAt(SelectableTextBlock block, IReadOnlyList<TextLink> links, Point point)
    {
        if (links.Count == 0)
        {
            return null;
        }

        // The rectangles of the address itself: a point after the end of a line is not on the address before it.
        var place = new Point(point.X - block.Padding.Left, point.Y - block.Padding.Top);
        foreach (var link in links)
        {
            foreach (var part in block.TextLayout.HitTestTextRange(link.Start, link.Length))
            {
                if (part.Contains(place))
                {
                    return link;
                }
            }
        }

        return null;
    }
}

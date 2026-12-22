// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Mobile.Controls;

/// <summary>What the texts of a row were made for: made again only when one of these changes.</summary>
internal readonly record struct MessageRowState(string Sender, double Width, bool IsUnread, bool IsSelected, string Time, string Count, string? Heading, int Marks);

/// <summary>
/// The texts of a row, shaped and cut to its width once, then drawn as often as needed: shaping them is most of the
/// cost of a row.
/// </summary>
internal sealed class MessageRowTexts : IDisposable
{
    public MessageRowTexts(MessageItemViewModel item, MessageRowLook look, MessageRowState state, double marksWidth)
    {
        State = state;
        Time = new TextLayout(state.Time, state.IsSelected ? look.Medium : look.Regular, look.CaptionSize, state.IsSelected || state.IsUnread ? look.Accent : look.Secondary);
        MarksWidth = Math.Max(look.Snap(Time.Width) + MessageRowLook.TimeRight, marksWidth);
        var left = MessageRowLook.Left + look.Avatar + MessageRowLook.AvatarToText;
        var room = Math.Max(1, state.Width - left - MessageRowLook.TextToMarks - MarksWidth - MessageRowLook.Right);

        var name = state.IsUnread ? look.SemiBold : look.Regular;
        var sender = state.Count.Length == 0 ? item.Sender : item.Sender + " " + state.Count;
        ValueSpan<TextRunProperties>[]? count = state.Count.Length == 0
            ? null
            : [new(item.Sender.Length, sender.Length - item.Sender.Length, new GenericTextRunProperties(look.Regular, look.BodySize, foregroundBrush: look.Secondary))];
        Sender = Cut(sender, name, look.BodySize, look.Primary, Math.Max(1, room - (state.IsUnread ? MessageRowLook.DotGapWhenCut + MessageRowLook.DotSize : 0)), count);
        DotLeft = Math.Min(Sender.Width + MessageRowLook.DotGap, room - MessageRowLook.DotSize);
        Subject = Cut(item.Subject, state.IsUnread ? look.Medium : look.Regular, look.SecondarySize, state.IsUnread ? look.Primary : look.Secondary, room);
        Initial = new TextLayout(item.Initial, look.Medium, look.InitialSize, look.Brush(item.AvatarBrushKey + ".Foreground") ?? look.Brush("Brush.Avatar.Foreground"));
        if (state.Heading is { } heading)
        {
            Heading = new TextLayout(heading, look.SemiBold, look.HeadingSize, look.Secondary, textTrimming: TextTrimming.CharacterEllipsis, maxWidth: Math.Max(1, state.Width), letterSpacing: 0.8, maxLines: 1);
        }
    }

    public MessageRowState State { get; }

    public TextLayout Sender { get; }

    public TextLayout Subject { get; }

    public TextLayout Time { get; }

    public TextLayout Initial { get; }

    public TextLayout? Heading { get; }

    /// <summary>Where the dot of an unread message starts, after the sender.</summary>
    public double DotLeft { get; }

    /// <summary>Width of the column of the time and the marks, on the right.</summary>
    public double MarksWidth { get; }

    public void Dispose()
    {
        Sender.Dispose();
        Subject.Dispose();
        Time.Dispose();
        Initial.Dispose();
        Heading?.Dispose();
    }

    private static TextLayout Cut(string text, Typeface typeface, double size, IBrush? brush, double width, IReadOnlyList<ValueSpan<TextRunProperties>>? parts = null) =>
        new(FirstLine(text), typeface, size, brush, textTrimming: TextTrimming.CharacterEllipsis, maxWidth: width, maxLines: 1, textStyleOverrides: parts);

    /// <summary>One line, whatever the message holds: its line breaks become spaces.</summary>
    private static string FirstLine(string text) =>
        text.AsSpan().IndexOfAny('\r', '\n') < 0 ? text : text.Replace('\r', ' ').Replace('\n', ' ');
}

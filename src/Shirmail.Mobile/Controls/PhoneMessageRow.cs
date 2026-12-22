// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Mobile.Controls;

/// <summary>
/// A row of the message list, drawn as one piece: a row made of controls (some thirty of them) took longer to prepare
/// than the screen leaves for a frame, and the list stuttered as rows came in. Its parts keep their meaning: the
/// avatar ticks the row, the star, when it shows, is pressed, and a screen reader finds both.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A control is not disposed: its texts are released when it leaves the page.")]
public sealed class PhoneMessageRow : ListBoxItem
{
    private readonly PhoneMessageList _list;
    private MessageItemViewModel? _item;
    private MessageRowTexts? _texts;
    private RowPart _pressed;
    private bool _held;

    internal PhoneMessageRow(PhoneMessageList list)
    {
        _list = list;
        Margin = new Thickness(0, 0, 0, MessageRowLook.RowGap);
    }

    internal enum RowPart
    {
        None,
        Avatar,
        Star,
    }

    internal MessageItemViewModel? Item => _item;

    /// <summary>The finger is on the avatar or on the star, not on the row itself.</summary>
    internal bool HoldsPart => _pressed is not RowPart.None;

    internal bool IsHeld => _held;

    /// <summary>The star shows (and is pressed) on a starred message and on the selected row; elsewhere the menu of the row sets it.</summary>
    internal bool ShowsStar => _item is { IsFlagged: true } || IsSelected;

    // Nothing of the theme of a list item applies: no template, no content, only what is drawn here.
    protected override Type StyleKeyOverride => typeof(PhoneMessageRow);

    /// <summary>The look changed (theme, colours, text size): measured and drawn again.</summary>
    internal void Refresh()
    {
        ReleaseTexts();
        InvalidateMeasure();
        InvalidateVisual();
    }

    internal Rect AreaOf(RowPart part)
    {
        var look = _list.Look;
        var top = HeadingRoom(look) + MessageRowLook.Top;
        return part switch
        {
            RowPart.Avatar => new Rect(MessageRowLook.Left, top + MessageRowLook.Gap, look.Avatar, look.Avatar),
            RowPart.Star => new Rect(Bounds.Width - MessageRowLook.Right - look.MarkBox, top + look.Content - look.MarkBox, look.MarkBox, look.MarkBox),
            _ => default,
        };
    }

    internal void Invoke(RowPart part)
    {
        var command = part switch
        {
            RowPart.Avatar => _list.PickCommand,
            RowPart.Star => _list.StarCommand,
            _ => null,
        };
        if (_item is { } item && command?.CanExecute(item) == true)
        {
            command.Execute(item);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new PhoneMessageRowPeer(this);

    protected override Size MeasureOverride(Size availableSize)
    {
        var look = _list.Look;
        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, look.BodyHeight + HeadingRoom(look));
    }

    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        var item = DataContext as MessageItemViewModel;
        if (ReferenceEquals(item, _item))
        {
            return;
        }

        var heading = _item?.HasGroupHeader == true;
        if (_item is not null)
        {
            _item.PropertyChanged -= OnItemChanged;
        }

        ReleaseTexts();
        _item = item;
        if (item is null)
        {
            return;
        }

        item.PropertyChanged += OnItemChanged;
        if (item.HasGroupHeader != heading)
        {
            InvalidateMeasure();
        }

        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ReleaseTexts();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Moved without changing size (the list prepares other rows around it): what is drawn stays the same.
        if (change.Property == IsSelectedProperty
            || (change.Property == BoundsProperty && change.GetOldValue<Rect>().Size != change.GetNewValue<Rect>().Size))
        {
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Properties.IsLeftButtonPressed && PartAt(e.GetPosition(this)) is var part and not RowPart.None)
        {
            // Not a press of the row: it neither opens the message nor changes the selection.
            _pressed = part;
            e.Handled = true;
            return;
        }

        SetHeld(true);
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        SetHeld(false);
        if (_pressed is var part and not RowPart.None)
        {
            _pressed = RowPart.None;
            e.Handled = true;
            if (PartAt(e.GetPosition(this)) == part)
            {
                Invoke(part);
            }

            return;
        }

        base.OnPointerReleased(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        // The finger went on to scroll the list, or the menu of the row opened.
        base.OnPointerCaptureLost(e);
        _pressed = RowPart.None;
        SetHeld(false);
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_item is not { } item || Bounds.Width <= 0)
        {
            return;
        }

        var look = _list.Look;
        var width = Bounds.Width;
        var background = IsSelected ? look.Selected : _held ? look.Pressed : null;
        // Transparent, the whole row still takes the finger.
        context.DrawRectangle(background ?? Brushes.Transparent, null, new RoundedRect(new Rect(Bounds.Size), look.Corner));

        var texts = Texts(item, look, width);
        var y = 0.0;
        if (texts.Heading is { } heading)
        {
            Draw(context, look, heading, 0, MessageRowLook.HeadingTop, look.HeadingBaseline);
            y = look.HeadingRoom;
        }

        if (item.ShowAccount && look.Brush(item.AccountBrushKey) is { } stripe)
        {
            context.DrawRectangle(stripe, null, new RoundedRect(new Rect(-10, y + 4, 3, Math.Max(0, Bounds.Height - y - 8)), 2));
        }

        if (IsSelected)
        {
            context.DrawRectangle(look.Stripe, null, new RoundedRect(new Rect(0, y + 10, 3, Math.Max(0, Bounds.Height - y - 20)), 2));
        }

        DrawAvatar(context, look, item, texts);

        var top = y + MessageRowLook.Top;
        var left = MessageRowLook.Left + look.Avatar + MessageRowLook.AvatarToText;
        Draw(context, look, texts.Sender, left, top, look.SenderBaseline);
        if (item.IsUnread)
        {
            context.DrawEllipse(look.Stripe, null, new Rect(
                look.Snap(left + texts.DotLeft),
                look.Snap(top + ((look.SenderHeight - MessageRowLook.DotSize) / 2)),
                MessageRowLook.DotSize,
                MessageRowLook.DotSize));
        }

        Draw(context, look, texts.Subject, left, top + look.SenderHeight + MessageRowLook.Gap, look.SubjectBaseline);
        Draw(context, look, texts.Time, width - MessageRowLook.Right - MessageRowLook.TimeRight - texts.Time.Width, top + MessageRowLook.Gap, look.TimeBaseline);
        DrawMarks(context, look, item);
    }

    /// <summary>The circle of the sender, or, while rows are being ticked, the circle that says whether this one is.</summary>
    private void DrawAvatar(DrawingContext context, MessageRowLook look, MessageItemViewModel item, MessageRowTexts texts)
    {
        var circle = AreaOf(RowPart.Avatar);
        if (!_list.IsPicking)
        {
            context.DrawEllipse(look.Brush(item.AvatarBrushKey), null, circle);
            texts.Initial.Draw(context, new Point(look.Snap(circle.Center.X - (texts.Initial.Width / 2)), look.Snap(circle.Center.Y - (texts.Initial.Height / 2))));
            return;
        }

        const double Border = 2;
        var line = item.IsPicked ? look.Ticked : look.Secondary;
        context.DrawEllipse(item.IsPicked ? look.Ticked : look.CircleFill, line is null ? null : new Avalonia.Media.Immutable.ImmutablePen(line, Border), circle.Deflate(Border / 2));
        if (item.IsPicked && look.TickedMark is { } mark)
        {
            DrawIcon(context, look, IconKind.Check, mark, circle.Center);
        }
    }

    /// <summary>Under the time, from the right: the star, the paper clip, the colour of the account.</summary>
    private void DrawMarks(DrawingContext context, MessageRowLook look, MessageItemViewModel item)
    {
        var star = AreaOf(RowPart.Star);
        if (ShowsStar && (item.IsFlagged ? look.Star : look.Secondary) is { } colour)
        {
            DrawIcon(context, look, item.IsFlagged ? IconKind.Star : IconKind.StarOutline, colour, star.Center);
        }

        var x = star.X;
        if (item.HasAttachments && look.IconBrush is { } clip)
        {
            x -= MessageRowLook.MarkGap + look.IconBox;
            DrawIcon(context, look, IconKind.Attachment, clip, new Point(x + (look.IconBox / 2), star.Center.Y));
        }

        if (item.ShowAccount && look.Brush(item.AccountBrushKey) is { } account)
        {
            x -= MessageRowLook.MarkGap + MessageRowLook.AccountDotRight + MessageRowLook.AccountDotSize;
            context.DrawEllipse(account, null, new Rect(x, star.Center.Y - (MessageRowLook.AccountDotSize / 2), MessageRowLook.AccountDotSize, MessageRowLook.AccountDotSize));
        }
    }

    private static void DrawIcon(DrawingContext context, MessageRowLook look, IconKind kind, IBrush brush, Point centre)
    {
        var icon = look.Icon(kind, brush);
        icon.Draw(context, new Point(look.Snap(centre.X - (icon.Width / 2)), look.Snap(centre.Y - (icon.Height / 2))));
    }

    /// <summary>On the line of the row, whatever font the characters came from (an emoji, another alphabet).</summary>
    private static void Draw(DrawingContext context, MessageRowLook look, TextLayout text, double x, double top, double baseline) =>
        text.Draw(context, new Point(look.Snap(x), look.Snap(top + baseline - text.Baseline)));

    private double HeadingRoom(MessageRowLook look) => _item?.HasGroupHeader == true ? look.HeadingRoom : 0;

    private MessageRowTexts Texts(MessageItemViewModel item, MessageRowLook look, double width)
    {
        var marks = (item.HasAttachments ? 1 : 0) + (item.ShowAccount ? 2 : 0);
        var state = new MessageRowState(item.Sender, width, item.IsUnread, IsSelected, item.TimeText, item.CountSuffix, item.GroupHeader, marks);
        if (_texts is { } made && made.State == state)
        {
            return made;
        }

        var room = look.MarkBox
                   + (item.HasAttachments ? MessageRowLook.MarkGap + look.IconBox : 0)
                   + (item.ShowAccount ? MessageRowLook.MarkGap + MessageRowLook.AccountDotRight + MessageRowLook.AccountDotSize : 0);
        ReleaseTexts();
        return _texts = new MessageRowTexts(item, look, state, room);
    }

    private void ReleaseTexts()
    {
        _texts?.Dispose();
        _texts = null;
    }

    private RowPart PartAt(Point point)
    {
        if (AreaOf(RowPart.Avatar).Inflate(6).Contains(point))
        {
            return RowPart.Avatar;
        }

        return ShowsStar && AreaOf(RowPart.Star).Inflate(4).Contains(point) ? RowPart.Star : RowPart.None;
    }

    private void SetHeld(bool held)
    {
        if (_held != held)
        {
            _held = held;
            InvalidateVisual();
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageItemViewModel.HasGroupHeader))
        {
            InvalidateMeasure();
        }

        InvalidateVisual();
    }
}

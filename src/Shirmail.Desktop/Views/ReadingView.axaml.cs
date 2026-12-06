// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Views;

public sealed partial class ReadingView : UserControl
{
    /// <summary>The width from which the bar names each action under its icon.</summary>
    private const double LabelledBarWidth = 560;

    private bool _narrow;
    private Dictionary<Control, Thickness>? _wideMargins;

    public ReadingView()
    {
        InitializeComponent();
        if (DeviceTraits.IsPhone)
        {
            ArrangeForPhone();
        }
        else
        {
            // Labels under the icons as long as they fit; the icons alone in a narrow pane.
            ActionBar.SizeChanged += (_, e) => ActionBar.Classes.Set("labelled", e.NewSize.Width >= LabelledBarWidth);
        }

        if (!DeviceTraits.IsPhone && MoreButton.Flyout is MenuFlyout more)
        {
            foreach (var item in more.Items.OfType<Control>().Where(c => c.Name?.StartsWith("PhoneMore", StringComparison.Ordinal) == true).ToList())
            {
                more.Items.Remove(item);
            }
        }
    }

    /// <summary>
    /// A phone: answer, answer all and forward at the top, beside the menu that names every other action. No row
    /// of icons to guess, no second set of buttons under the message.
    /// </summary>
    private void ArrangeForPhone()
    {
        Control[] hidden =
        [
            ArchiveButton, SpamButton, NotSpamButton, SnoozeButton, DeleteButton, ToggleReadButton, MoveButton,
            ReplyBar, WebReplyBar, MessageDetailsButton, HeaderReplyButton, PositionText, PreviousButton, NextButton,
        ];
        foreach (var control in hidden)
        {
            control.SetValue(IsVisibleProperty, false, BindingPriority.Animation);
        }

        ActionButtons.Children.Remove(MoreButton);
        MoreButton.Classes.Add("barAction");
        MoreLabel.IsVisible = true;
        BackButton.Classes.Add("barAction");
        BackLabel.IsVisible = true;
        ActionButtons.Children.Remove(BackButton);
        PhoneActions.Children.Insert(0, BackButton);
        PhoneActions.Children.Add(MoreButton);
        ActionButtons.IsVisible = false;
        PhoneActions.IsVisible = true;
        ReadingSubject.FontSize = 20;

        // The next or previous message with a sideways sweep: over the message (its web view tells), or here.
        AddHandler(MessageContentView.SweptEvent, (_, e) => Sweep(e.Next));
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            _sweepStart = e.Pointer.Type == Avalonia.Input.PointerType.Touch ? e.GetPosition(this) : null;
            _sweepTime = DateTime.UtcNow;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_sweepStart is not { } start || DateTime.UtcNow - _sweepTime > TimeSpan.FromMilliseconds(700))
            {
                return;
            }

            _sweepStart = null;
            var end = e.GetPosition(this);
            var (dx, dy) = (end.X - start.X, end.Y - start.Y);
            if (Math.Abs(dx) >= 80 && Math.Abs(dy) <= Math.Abs(dx) / 2)
            {
                Sweep(dx < 0);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private Point? _sweepStart;
    private DateTime _sweepTime;

    private DateTime _lastSweep;

    // A sweep over the message can be seen twice (its web view and this page): one message at a time.
    private void Sweep(bool next)
    {
        if (DateTime.UtcNow - _lastSweep < TimeSpan.FromMilliseconds(500))
        {
            return;
        }

        _lastSweep = DateTime.UtcNow;
        UiTasks.Observe(TurnAsync(next));
    }

    // The message leaves on the side of the sweep and the next one comes in from the other side, like a card.
    private async Task TurnAsync(bool next)
    {
        if (DataContext is not ViewModels.MailboxViewModel mailbox
            || (next ? mailbox.SelectNextCommand : mailbox.SelectPreviousCommand) is not { } command || !command.CanExecute(null))
        {
            return;
        }

        Control[] cards = [TitleRow, SenderHeader, InvitationCard, BodyScroll, WebTopScroll];
        var shift = Bounds.Width * 0.35;
        WebBody.SlideAway(next);
        await Slide(cards, 0, next ? -shift : shift, 1, 0, 140, t => t * t);
        command.Execute(null);
        await Slide(cards, next ? shift : -shift, 0, 0, 1, 220, t => 1 - Math.Pow(1 - t, 3));
    }

    // Moves the cards frame by frame and leaves them as they end: nothing of a previous slide stays applied.
    private static async Task Slide(Control[] cards, double fromX, double toX, double fromOpacity, double toOpacity, int milliseconds, Func<double, double> ease)
    {
        var moves = cards.Select(card =>
        {
            if (card.RenderTransform is not Avalonia.Media.TranslateTransform move)
            {
                move = new Avalonia.Media.TranslateTransform();
                card.RenderTransform = move;
            }

            return move;
        }).ToArray();

        void Apply(double progress)
        {
            var eased = ease(progress);
            for (var i = 0; i < cards.Length; i++)
            {
                var card = cards[i];
                moves[i].X = fromX + ((toX - fromX) * eased);
                card.Opacity = fromOpacity + ((toOpacity - fromOpacity) * eased);
            }
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        double progress;
        do
        {
            progress = Math.Clamp(clock.Elapsed.TotalMilliseconds / milliseconds, 0, 1);
            Apply(progress);
            if (progress < 1)
            {
                await Task.Delay(16);
            }
        }
        while (progress < 1);
    }

    /// <summary>
    /// Narrow (a phone): the text uses the whole width, instead of starting after the sender's picture as on a
    /// wide reading pane.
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
        Control[] columns = [TitleRow, SenderHeader, BodyColumn, WebTopColumn, InvitationCard, WebBody, WebReplyBar];
        _wideMargins ??= columns.ToDictionary(c => c, c => c.Margin);
        if (narrow)
        {
            TitleRow.Margin = new Thickness(16, 4, 8, 0);
            SenderHeader.Margin = new Thickness(16, 12, 8, 6);
            BodyColumn.Margin = new Thickness(16, 8, 16, 24);
            WebTopColumn.Margin = new Thickness(16, 6, 16, 10);
            InvitationCard.Margin = new Thickness(16, 4, 16, 6);
            WebBody.Margin = new Thickness(8, 0, 8, 0);
            WebReplyBar.Margin = new Thickness(16, 10, 16, 6);
            // The position and its arrows on a line of their own, above: the subject keeps the whole width, in full.
            Grid.SetRow(ReadingSubject, 1);
            Grid.SetColumnSpan(ReadingSubject, 4);
            ReadingSubject.MaxLines = 0;
        }
        else
        {
            Grid.SetRow(ReadingSubject, 0);
            Grid.SetColumnSpan(ReadingSubject, 1);
            ReadingSubject.MaxLines = 3;
            foreach (var (control, margin) in _wideMargins)
            {
                control.Margin = margin;
            }
        }
    }
}

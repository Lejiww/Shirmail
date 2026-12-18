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

    /// <summary>A long subject shows its first lines; a tap on it shows it whole, until another message opens.</summary>
    private const int SubjectLines = 3;
    private bool _subjectWhole;

    public ReadingView()
    {
        InitializeComponent();

        // "New folder…" opens its dialog over the window: the list of folders closes first.
        MoveNewFolder.Click += (_, _) => MoveButton.Flyout?.Hide();
        SelectionMoveNewFolder.Click += (_, _) => SelectionMoveButton.Flyout?.Hide();
        if (DeviceTraits.IsPhone)
        {
            ArrangeForPhone();
        }
        else
        {
            // Labels under the icons as long as they fit; the icons alone in a narrow pane.
            ActionBar.SizeChanged += (_, e) => ActionBar.Classes.Set("labelled", e.NewSize.Width >= LabelledBarWidth);
        }

        ReadingSubject.Tapped += (_, _) => ShowWholeSubject(!_subjectWhole);
        ReadingSubject.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty)
            {
                ShowWholeSubject(false);
            }
        };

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
        ReadingSubject.FontSize = 18;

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
            // The position and its arrows on a line of their own, above: the subject keeps the whole width.
            Grid.SetRow(ReadingSubject, 1);
            Grid.SetColumnSpan(ReadingSubject, 4);
        }
        else
        {
            Grid.SetRow(ReadingSubject, 0);
            Grid.SetColumnSpan(ReadingSubject, 1);
            foreach (var (control, margin) in _wideMargins)
            {
                control.Margin = margin;
            }
        }
    }

    private void ShowWholeSubject(bool whole)
    {
        _subjectWhole = whole;
        ReadingSubject.MaxLines = whole ? 0 : SubjectLines;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class EventEditorView : UserControl
{
    private static readonly TimeSpan SuggestDelay = TimeSpan.FromMilliseconds(120);

    private int _suggestion;
    private bool _accepting;

    public EventEditorView()
    {
        InitializeComponent();
        EventNewAttendee.TextChanged += (_, _) => OnAttendeeTyped();
        EventNewAttendee.LostFocus += (_, _) => CloseSuggestions();
        EventNewAttendee.AddHandler(KeyDownEvent, OnAttendeeKeyDown, RoutingStrategies.Tunnel);
        AttendeeList.AddHandler(PointerPressedEvent, OnSuggestionPressed, RoutingStrategies.Tunnel);
        AttendeeList.AddHandler(PointerMovedEvent, OnSuggestionHovered, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        if (DeviceTraits.IsPhone)
        {
            // The width of a phone goes to the fields: the row icons stay on wider screens.
            EventFields.Margin = new Avalonia.Thickness(16, 16, 16, 10);
            EventFields.Classes.Add("narrow");
            // The day on its own line, the two times under it.
            EventTimeLine.ColumnDefinitions = new ColumnDefinitions("*,Auto,*");
            EventTimeLine.RowDefinitions = new RowDefinitions("Auto,8,Auto");
            Grid.SetColumnSpan(EventStartDate, 3);
            // Times to the minute with a picker made for a finger. The lists of quarters of an hour leave the page:
            // they would still be bound to the times, and could clear them.
            EventTimeLine.Children.Remove(EventStartTime);
            EventTimeLine.Children.Remove(EventEndTime);
            foreach (var (control, column) in new (Control, int)[] { (EventStartClock, 0), (EventTimeArrow, 1), (EventEndClock, 2) })
            {
                Grid.SetRow(control, 2);
                Grid.SetColumn(control, column);
                control.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(EventEditorViewModel.ShowTimes)));
            }

            foreach (var picker in new[] { EventStartClock, EventEndClock })
            {
                picker.TemplateApplied += (_, e) => FitClockOver(picker, e.NameScope.Find<Avalonia.Controls.Primitives.Popup>("PART_Popup"));
            }

            DataContextChanged += (_, _) =>
            {
                var clock = Editor?.Uses24HourClock != false ? "24HourClock" : "12HourClock";
                EventStartClock.ClockIdentifier = clock;
                EventEndClock.ClockIdentifier = clock;
            };

            EventHeaderContent.Margin = new Avalonia.Thickness(16, 12, 8, 14);
            EventFooter.Padding = new Avalonia.Thickness(16, 10);
        }
    }

    private EventEditorViewModel? Editor => DataContext as EventEditorViewModel;

    /// <summary>The wheels of a time picker open over the field itself, as wide as it, never past the screen.</summary>
    private static void FitClockOver(TimePicker picker, Avalonia.Controls.Primitives.Popup? popup)
    {
        if (popup is null)
        {
            return;
        }

        popup.Opened += (_, _) =>
        {
            if (popup.Child is Control wheels)
            {
                wheels.Width = picker.Bounds.Width;
            }
        };
    }

    /// <summary>People offered under the participants field (tests).</summary>
    internal IReadOnlyList<RecipientSuggestionItem> Suggestions =>
        AttendeePopup.IsOpen ? AttendeeList.ItemsSource as IReadOnlyList<RecipientSuggestionItem> ?? [] : [];

    private void OnAttendeeTyped()
    {
        if (_accepting || Editor is not { } editor)
        {
            return;
        }

        var text = EventNewAttendee.Text ?? string.Empty;
        UiTasks.Observe(SuggestAsync(editor, text[..Math.Clamp(EventNewAttendee.CaretIndex, 0, text.Length)]));
    }

    private async Task SuggestAsync(EventEditorViewModel editor, string typedSoFar)
    {
        var number = ++_suggestion;
        await Task.Delay(SuggestDelay);
        if (number != _suggestion)
        {
            return;
        }

        var items = await editor.SuggestAttendeesAsync(typedSoFar, CancellationToken.None);
        if (number != _suggestion || !EventNewAttendee.IsFocused)
        {
            return;
        }

        if (items.Count == 0)
        {
            CloseSuggestions();
            return;
        }

        AttendeeList.ItemsSource = items;
        AttendeeList.SelectedIndex = 0;
        AttendeePopup.MinWidth = EventNewAttendee.Bounds.Width;
        AttendeePopup.IsOpen = true;
        editor.IsSuggesting = true;
    }

    private void OnAttendeeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        // Enter adds what was typed, or the person offered when the list is open.
        if (!AttendeePopup.IsOpen || AttendeeList.ItemCount == 0)
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && Editor is { } editor && editor.AddAttendeeCommand.CanExecute(null))
            {
                editor.AddAttendeeCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                AttendeeList.SelectedIndex = (AttendeeList.SelectedIndex + 1) % AttendeeList.ItemCount;
                e.Handled = true;
                break;
            case Key.Up:
                AttendeeList.SelectedIndex = (AttendeeList.SelectedIndex - 1 + AttendeeList.ItemCount) % AttendeeList.ItemCount;
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Tab:
                Accept(AttendeeList.SelectedItem as RecipientSuggestionItem);
                e.Handled = true;
                break;
            case Key.Escape:
                CloseSuggestions();
                e.Handled = true;
                break;
        }
    }

    private void OnSuggestionHovered(object? sender, PointerEventArgs e)
    {
        if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is RecipientSuggestionItem item
            && !ReferenceEquals(AttendeeList.SelectedItem, item))
        {
            AttendeeList.SelectedItem = item;
        }
    }

    private void OnSuggestionPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is RecipientSuggestionItem item)
        {
            Accept(item);
            e.Handled = true;
        }
    }

    /// <summary>The person offered becomes a participant in place of what was typed, ready for the next one.</summary>
    internal void Accept(RecipientSuggestionItem? item)
    {
        if (item is null || Editor is not { } editor)
        {
            return;
        }

        _accepting = true;
        try
        {
            editor.AcceptSuggestion(item);
        }
        finally
        {
            _accepting = false;
        }

        CloseSuggestions();
        EventNewAttendee.Focus();
    }

    private void CloseSuggestions()
    {
        _suggestion++;
        AttendeePopup.IsOpen = false;
        if (Editor is { IsSuggesting: true } editor)
        {
            editor.IsSuggesting = false;
        }
    }

    private EventEditorViewModel? _followed;

    // Escape reaches the window first: the editor then asks the list to close.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_followed is not null)
        {
            _followed.PropertyChanged -= OnEditorChanged;
        }

        _followed = Editor;
        if (_followed is not null)
        {
            _followed.PropertyChanged += OnEditorChanged;
        }
    }

    /// <summary>Ctrl+Enter saves from any field, the notes included.</summary>
    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control && Editor is { IsEditable: true } editor && editor.SaveCommand.CanExecute(null))
        {
            e.Handled = true;
            UiTasks.Observe(editor.SaveCommand.ExecuteAsync(null));
        }
    }

    /// <summary>A detail just added: its field takes the focus, ready to be typed in.</summary>
    private static void FocusWhenShown(Control field) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => field.Focus(NavigationMethod.Tab), Avalonia.Threading.DispatcherPriority.Loaded);

    private void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_followed is { } shown && IsLoaded)
        {
            switch (e.PropertyName)
            {
                case nameof(EventEditorViewModel.ShowLocation) when shown.ShowLocation:
                    FocusWhenShown(EventLocation);
                    break;
                case nameof(EventEditorViewModel.ShowNotes) when shown.ShowNotes:
                    FocusWhenShown(EventDescription);
                    break;
                case nameof(EventEditorViewModel.ShowPeople) when shown.ShowPeople:
                    FocusWhenShown(EventNewAttendee);
                    break;
            }
        }

        if (e.PropertyName == nameof(EventEditorViewModel.IsSuggesting) && _followed is { IsSuggesting: false } && AttendeePopup.IsOpen)
        {
            CloseSuggestions();
        }
    }
}

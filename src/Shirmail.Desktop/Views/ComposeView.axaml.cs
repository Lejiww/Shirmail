// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

public sealed partial class ComposeView : UserControl
{
    /// <summary>Pause in typing before suggestions are looked up.</summary>
    private static readonly TimeSpan SuggestDelay = TimeSpan.FromMilliseconds(120);

    private readonly DispatcherTimer _autoSave;
    private TextBox? _recipientBox;
    // Raised by each keystroke: a lookup whose number is no longer current is dropped.
    private int _suggestion;
    private bool _accepting;

    public ComposeView()
    {
        InitializeComponent();
        foreach (var box in new[] { ToRecipients, CcRecipients, BccRecipients })
        {
            box.InputBox.TextChanged += OnRecipientTextChanged;
            box.InputBox.LostFocus += (_, _) => CloseSuggestions();
        }

        RecipientList.AddHandler(PointerPressedEvent, OnSuggestionPressed, RoutingStrategies.Tunnel);

        // Files dragged from the explorer onto the message are attached.
        ComposeRoot.AddHandler(DragDrop.DragEnterEvent, OnFilesDragOver);
        ComposeRoot.AddHandler(DragDrop.DragOverEvent, OnFilesDragOver);
        ComposeRoot.AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropOverlay.IsVisible = false);
        ComposeRoot.AddHandler(DragDrop.DropEvent, OnFilesDropped);

        // The templates are read again each time their list opens (they may have changed elsewhere).
        if (TemplatesButton.Flyout is { } templates)
        {
            templates.Opened += (_, _) =>
            {
                if (Compose is { } compose)
                {
                    UiTasks.Observe(compose.LoadTemplatesAsync());
                }
            };
        }

        _autoSave = new DispatcherTimer { Interval = ComposeViewModel.AutoSaveInterval };
        _autoSave.Tick += (_, _) =>
        {
            if (Compose is { } compose)
            {
                UiTasks.Observe(compose.AutoSaveAsync());
            }
        };

        // The pointer moves the highlight, like the arrow keys: Enter then takes the one under the pointer.
        RecipientList.AddHandler(PointerMovedEvent, OnSuggestionHovered, RoutingStrategies.Tunnel);
    }

    private ComposeViewModel? Compose => DataContext as ComposeViewModel;

    /// <summary>Suggestions shown under a recipient field (tests).</summary>
    internal IReadOnlyList<RecipientSuggestionItem> Suggestions =>
        RecipientPopup.IsOpen ? RecipientList.ItemsSource as IReadOnlyList<RecipientSuggestionItem> ?? [] : [];

    private TopLevel? _topLevel;

    // The keys of the suggestions are taken at the window, before the shortcuts of the editor. Escape closes the
    // message only once everything above it had its turn (a drop-down list, a menu, a dialog).
    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyDownEvent, OnRecipientKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        _topLevel?.AddHandler(KeyDownEvent, OnEscapeKeyDown, RoutingStrategies.Bubble);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _autoSave.Stop();
        _topLevel?.RemoveHandler(KeyDownEvent, OnRecipientKeyDown);
        _topLevel?.RemoveHandler(KeyDownEvent, OnEscapeKeyDown);
        _topLevel = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        _autoSave.Start();
        // Empty recipients: start there; otherwise (reply) start in the body.
        if (Compose?.ToField.IsEmpty != false)
        {
            ToRecipients.InputBox.Focus();
        }
        else
        {
            BodyBox.Focus();
            BodyBox.CaretIndex = 0;
        }
    }

    private void OnRecipientTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_accepting || sender is not TextBox { IsFocused: true } box || Compose is not { } compose)
        {
            return;
        }

        if (FieldOf(box) is not { } field)
        {
            return;
        }

        var text = box.Text ?? string.Empty;
        UiTasks.Observe(SuggestAsync(box, field, compose, text[..Math.Clamp(box.CaretIndex, 0, text.Length)]));
    }

    private RecipientFieldViewModel? FieldOf(TextBox box) =>
        new[] { ToRecipients, CcRecipients, BccRecipients }.FirstOrDefault(r => ReferenceEquals(r.InputBox, box))?.Field;

    private async Task SuggestAsync(TextBox box, RecipientFieldViewModel field, ComposeViewModel compose, string typedSoFar)
    {
        var number = ++_suggestion;
        await Task.Delay(SuggestDelay);
        if (number != _suggestion)
        {
            return;
        }

        var items = await compose.SuggestRecipientsAsync(field, typedSoFar, CancellationToken.None);
        if (number != _suggestion || !box.IsFocused)
        {
            return;
        }

        if (items.Count == 0)
        {
            CloseSuggestions();
            return;
        }

        _recipientBox = box;
        RecipientList.ItemsSource = items;
        RecipientList.SelectedIndex = 0;
        RecipientPopup.PlacementTarget = box;
        RecipientPopup.MinWidth = box.Bounds.Width;
        RecipientPopup.IsOpen = true;
    }

    private void OnRecipientKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (!RecipientPopup.IsOpen || RecipientList.ItemCount == 0 || _recipientBox is not { IsFocused: true })
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                RecipientList.SelectedIndex = (RecipientList.SelectedIndex + 1) % RecipientList.ItemCount;
                e.Handled = true;
                break;
            case Key.Up:
                RecipientList.SelectedIndex = (RecipientList.SelectedIndex - 1 + RecipientList.ItemCount) % RecipientList.ItemCount;
                e.Handled = true;
                break;
            case Key.Enter:
                Accept(RecipientList.SelectedItem as RecipientSuggestionItem);
                e.Handled = true;
                break;
            case Key.Tab:
                // Accepted, and the focus moves on as usual.
                Accept(RecipientList.SelectedItem as RecipientSuggestionItem);
                break;
            case Key.Escape:
                CloseSuggestions();
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// Escape, when nothing else took it, closes the message (its draft is saved). Not while a dialog or a
    /// confirmation covers the editor, nor from a pop-up (menu, drop-down list) still open above it.
    /// </summary>
    private void OnEscapeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || RecipientPopup.IsOpen
            || Compose is not { } compose || IsCovered() || !IsOwnKey(e.Source))
        {
            return;
        }

        e.Handled = true;
        if (compose.CloseCommand.CanExecute(null))
        {
            compose.CloseCommand.Execute(null);
        }
    }

    /// <summary>A key pressed in this editor, or in its window with nothing focused (never inside a pop-up).</summary>
    private bool IsOwnKey(object? source) => source switch
    {
        TopLevel top => ReferenceEquals(top, _topLevel),
        Avalonia.Visual visual => this.IsVisualAncestorOf(visual) || ReferenceEquals(visual, this),
        _ => false,
    };

    /// <summary>A dialog or a confirmation is shown over the editor.</summary>
    private bool IsCovered() => _topLevel?.DataContext switch
    {
        ComposeWindowViewModel host => host.HasDialog || host.HasOverlay,
        ShellViewModel shell => shell.HasOverlay && !ReferenceEquals(shell.Overlay, Compose),
        _ => false,
    };

    private void OnSuggestionHovered(object? sender, PointerEventArgs e)
    {
        if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is RecipientSuggestionItem item
            && !ReferenceEquals(RecipientList.SelectedItem, item))
        {
            RecipientList.SelectedItem = item;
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

    /// <summary>Replaces the recipient being typed by <paramref name="item"/>, ready for the next one.</summary>
    internal void Accept(RecipientSuggestionItem? item)
    {
        if (item is null || _recipientBox is not { } box || FieldOf(box) is not { } field)
        {
            return;
        }

        // The person becomes a chip in place of what was typed.
        _accepting = true;
        try
        {
            field.Add(item.Address);
        }
        finally
        {
            _accepting = false;
        }

        CloseSuggestions();
    }

    private ComposeViewModel? _subscribed;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribed is not null)
        {
            _subscribed.TemplateInserted -= OnTemplateInserted;
        }

        _subscribed = Compose;
        if (_subscribed is not null)
        {
            _subscribed.TemplateInserted += OnTemplateInserted;
        }
    }

    /// <summary>A template chosen: the list closes; in plain text, the text goes where the caret is.</summary>
    private void OnTemplateInserted(object? sender, (string Text, string Html) template)
    {
        TemplatesButton.Flyout?.Hide();
        if (Compose is not { IsFormatted: false })
        {
            return;
        }

        var body = BodyBox.Text ?? string.Empty;
        var caret = Math.Clamp(BodyBox.CaretIndex, 0, body.Length);
        BodyBox.Text = body.Insert(caret, template.Text);
        BodyBox.CaretIndex = caret + template.Text.Length;
        BodyBox.Focus();
    }
    private static bool HasFiles(DragEventArgs e) => e.DataTransfer.Contains(DataFormat.File);

    private void OnFilesDragOver(object? sender, DragEventArgs e)
    {
        if (!HasFiles(e))
        {
            return;
        }

        e.DragEffects = DragDropEffects.Copy;
        DropOverlay.IsVisible = true;
        e.Handled = true;
    }

    private async void OnFilesDropped(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        if (!HasFiles(e) || Compose is not { } compose || e.DataTransfer.TryGetFiles() is not { } items)
        {
            return;
        }

        e.Handled = true;
        compose.AddFiles(await PickedFiles.ReadAsync(items.OfType<IStorageFile>(), CancellationToken.None));
    }
    private void CloseSuggestions()
    {
        _suggestion++;
        RecipientPopup.IsOpen = false;
    }
}

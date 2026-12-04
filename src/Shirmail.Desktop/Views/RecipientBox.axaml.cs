// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Views;

/// <summary>
/// A recipient field as chips (<see cref="RecipientFieldViewModel"/>). The chips are made from the
/// <c>ChipTemplate</c> and kept before the text box; the text box and the field are kept in step here (not by a
/// binding), since typing a separator changes the text while it is being typed.
/// </summary>
public sealed partial class RecipientBox : UserControl
{
    public static readonly StyledProperty<string?> PlaceholderProperty = AvaloniaProperty.Register<RecipientBox, string?>(nameof(Placeholder));

    private RecipientFieldViewModel? _field;
    private bool _syncing;
    // Each chip's request to close its panel, unsubscribed when the chips are made again.
    private readonly List<(RecipientChipViewModel Chip, EventHandler Close)> _panelHandlers = [];

    public RecipientBox()
    {
        InitializeComponent();
        Input.TextChanged += OnInputChanged;
        Input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        // Leaving the text: what was typed becomes a chip (red when it is not an address).
        Input.LostFocus += (_, _) => _field?.Commit();
        Input.GotFocus += (_, _) => UpdatePlaceholder();
        Frame.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, Frame) || ReferenceEquals(e.Source, Chips))
            {
                Input.Focus();
                e.Handled = true;
            }
        };
    }

    /// <summary>Shown in the empty field.</summary>
    public string? Placeholder
    {
        get => GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    /// <summary>The text being typed (suggestions are looked up from it).</summary>
    public TextBox InputBox => Input;

    public RecipientFieldViewModel? Field => _field;

    /// <summary>The chips shown (tests).</summary>
    internal IReadOnlyList<Button> ChipButtons => [.. Chips.Children.OfType<Button>()];

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlaceholderProperty)
        {
            UpdatePlaceholder();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_field is not null)
        {
            _field.Chips.CollectionChanged -= OnChipsChanged;
            _field.PropertyChanged -= OnFieldChanged;
            _field.CopyRequested -= OnCopyRequested;
            _field.EditRequested -= OnEditRequested;
        }

        _field = DataContext as RecipientFieldViewModel;
        if (_field is not null)
        {
            _field.Chips.CollectionChanged += OnChipsChanged;
            _field.PropertyChanged += OnFieldChanged;
            _field.CopyRequested += OnCopyRequested;
            _field.EditRequested += OnEditRequested;
        }

        RebuildChips();
        SyncInput();
        UpdatePlaceholder();
    }

    private Button Build(RecipientChipViewModel chip)
    {
        var template = (IDataTemplate)Resources["ChipTemplate"]!;
        var button = (Button)template.Build(chip)!;
        button.DataContext = chip;
        if (button.Flyout is { } panel)
        {
            panel.Opened += (_, _) => UiTasks.Observe(chip.OpenAsync(CancellationToken.None));
            EventHandler close = (_, _) => panel.Hide();
            chip.PanelCloseRequested += close;
            _panelHandlers.Add((chip, close));
        }

        return button;
    }

    private void OnChipsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_field is null)
        {
            return;
        }

        RebuildChips();
        UpdatePlaceholder();
    }

    /// <summary>The list is short: the chips are made again in order, the text box staying last.</summary>
    private void RebuildChips()
    {
        foreach (var (chip, close) in _panelHandlers)
        {
            chip.PanelCloseRequested -= close;
        }

        _panelHandlers.Clear();
        while (Chips.Children.Count > 1)
        {
            (Chips.Children[0] as Button)?.Flyout?.Hide();
            Chips.Children.RemoveAt(0);
        }

        for (var i = 0; i < (_field?.Chips.Count ?? 0); i++)
        {
            Chips.Children.Insert(i, Build(_field!.Chips[i]));
        }
    }

    /// <summary>Chips whose panel request is listened to (tests).</summary>
    internal int PanelHandlerCount => _panelHandlers.Count;

    private void OnFieldChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RecipientFieldViewModel.Typed))
        {
            SyncInput();
        }
        else if (e.PropertyName == nameof(RecipientFieldViewModel.IsEmpty))
        {
            UpdatePlaceholder();
        }
    }

    private void OnInputChanged(object? sender, TextChangedEventArgs e)
    {
        if (_syncing || _field is null)
        {
            return;
        }

        _field.Typed = Input.Text ?? string.Empty;
        SyncInput();
    }

    /// <summary>The text box shows what the field still has typed (a separator turned the rest into chips).</summary>
    private void SyncInput()
    {
        var typed = _field?.Typed ?? string.Empty;
        if (string.Equals(Input.Text ?? string.Empty, typed, StringComparison.Ordinal))
        {
            return;
        }

        _syncing = true;
        try
        {
            Input.Text = typed;
            Input.CaretIndex = typed.Length;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _field is null || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        var empty = string.IsNullOrEmpty(Input.Text);
        switch (e.Key)
        {
            case Key.Back when empty:
                _field.BackspaceOnEmpty();
                e.Handled = true;
                break;
            case Key.Delete when empty && _field.Chips.FirstOrDefault(c => c.IsSelected) is { } selected:
                _field.Remove(selected);
                e.Handled = true;
                break;
            case Key.Enter when !empty:
                // When suggestions are open, the compose view handles Enter first.
                _field.Commit();
                e.Handled = true;
                break;
        }
    }

    private void OnEditRequested(object? sender, EventArgs e)
    {
        SyncInput();
        Input.Focus();
        Input.CaretIndex = Input.Text?.Length ?? 0;
    }

    private void OnCopyRequested(object? sender, string address)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            UiTasks.Observe(clipboard.SetTextAsync(address));
        }
    }

    private void UpdatePlaceholder() => Input.PlaceholderText = _field is null || _field.IsEmpty ? Placeholder : null;
}

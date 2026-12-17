// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Desktop.Icons;

namespace Shirmail.Desktop.ViewModels;

/// <summary>One thing the command bar can do: its name, its key when it has one, and the command behind it.</summary>
public sealed record CommandBarItem(string Title, IconKind Icon, ICommand Command, string Shortcut = "", object? Parameter = null)
{
    public bool HasShortcut => Shortcut.Length > 0;
}

/// <summary>
/// The command bar: what Shirmail can do right now, found by typing a few letters and run with Enter. Each
/// line shows its keyboard shortcut, so the bar is also where the shortcuts are learned.
/// </summary>
public sealed partial class CommandBarViewModel : ObservableObject
{
    private readonly IReadOnlyList<CommandBarItem> _all;
    private readonly CultureInfo _culture;

    public CommandBarViewModel(IReadOnlyList<CommandBarItem> items, CultureInfo culture, string hint = "")
    {
        _all = items;
        _culture = culture;
        Hint = hint;
        Filter();
    }

    /// <summary>How to use the bar, and the keys that open it as they are now.</summary>
    public string Hint { get; }

    public ObservableCollection<CommandBarItem> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial CommandBarItem? SelectedItem { get; set; }

    partial void OnQueryChanged(string value) => Filter();

    public event EventHandler? CloseRequested;

    /// <summary>Keeps the lines that have every word typed, capitals and accents ignored.</summary>
    private void Filter()
    {
        var words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Items.Clear();
        foreach (var item in _all)
        {
            if (words.All(word => _culture.CompareInfo.IndexOf(item.Title, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0))
            {
                Items.Add(item);
            }
        }

        SelectedItem = Items.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Moves the selection up or down, stopping at both ends.</summary>
    public void Move(int step)
    {
        if (Items.Count == 0)
        {
            return;
        }

        var index = SelectedItem is null ? 0 : Items.IndexOf(SelectedItem) + step;
        SelectedItem = Items[Math.Clamp(index, 0, Items.Count - 1)];
    }

    /// <summary>Runs a line (the selected one when none is given): the bar closes first, the command may open a page.</summary>
    [RelayCommand]
    private void Run(CommandBarItem? item)
    {
        item ??= SelectedItem;
        if (item is null)
        {
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
        if (item.Command.CanExecute(item.Parameter))
        {
            item.Command.Execute(item.Parameter);
        }
    }
}

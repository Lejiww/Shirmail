// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Desktop.Shortcuts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>A gesture of an action in the list, with what removes it.</summary>
public sealed record ShortcutGestureChip(ShortcutRow Row, ShortcutGesture Gesture, string Text, string RemoveName);

/// <summary>One action in the list of shortcuts: its name, its gestures and whether they are the ones by default.</summary>
public sealed partial class ShortcutRow : ObservableObject
{
    public ShortcutRow(ShortcutAction action, string name, string category)
    {
        Action = action;
        Name = name;
        Category = category;
    }

    public ShortcutAction Action { get; }

    public IconKind Icon => Action.Icon;

    public string Name { get; }

    public string Category { get; }

    public ObservableCollection<ShortcutGestureChip> Gestures { get; } = [];

    [ObservableProperty]
    public partial string StateText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsChanged { get; set; }

    [ObservableProperty]
    public partial bool CanAdd { get; set; }

    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;

    public string AddName { get; set; } = string.Empty;

    public string ResetName { get; set; } = string.Empty;
}

/// <summary>A category of the filter ("All" when null).</summary>
public sealed record ShortcutCategoryOption(ShortcutCategory? Category, string Text)
{
    public override string ToString() => Text;
}

/// <summary>
/// Settings → Keyboard shortcuts: every action with its gestures, found by its name or a gesture, filtered by group. A
/// gesture is recorded by pressing it (Escape cancels); one that another action answers where they meet is not taken
/// silently: the user cancels or gives it to this action, which takes it from the other. Reset per action or all at once.
/// </summary>
public sealed partial class ShortcutSettingsViewModel : ObservableObject
{
    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;

    private readonly ShortcutService _shortcuts;
    private readonly Localizer _localizer;
    private readonly Action<Func<UserPreferences, UserPreferences>> _update;
    private ShortcutMap _map;

    public ShortcutSettingsViewModel(
        ShortcutService shortcuts,
        Localizer localizer,
        Action<Func<UserPreferences, UserPreferences>> update)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);
        _shortcuts = shortcuts;
        _localizer = localizer;
        _update = update;
        _map = shortcuts.Map;
        Categories =
        [
            new ShortcutCategoryOption(null, localizer["shortcuts.category.all"]),
            .. Enum.GetValues<ShortcutCategory>().Select(c => new ShortcutCategoryOption(c, localizer[$"shortcuts.category.{c}"])),
        ];
        Rows = [.. ShortcutRegistry.Actions.Select(a => new ShortcutRow(a, localizer[a.LabelKey], localizer[$"shortcuts.category.{a.Category}"]))];
        SelectedCategory = Categories[0];
        Refresh();
        shortcuts.PropertyChanged += OnShortcutsChanged;
    }

    /// <summary>The page is closed: it stops following the shortcuts, which outlive it.</summary>
    public void Detach() => _shortcuts.PropertyChanged -= OnShortcutsChanged;

    private void OnShortcutsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(_map, _shortcuts.Map) && !IsCapturing)
        {
            _map = _shortcuts.Map;
            Refresh();
        }
    }

    public IReadOnlyList<ShortcutCategoryOption> Categories { get; }

    public IReadOnlyList<ShortcutRow> Rows { get; }

    [ObservableProperty]
    public partial ShortcutCategoryOption SelectedCategory { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    public bool CharacterShortcuts
    {
        get => _shortcuts.CharacterShortcuts;
        set
        {
            _update(p => p with { CharacterShortcuts = value });
            OnPropertyChanged();
            Refresh();
        }
    }

    /// <summary>What the platform keeps for itself, said once under the list.</summary>
    public string PlatformNote => _localizer[ShortcutService.IsMacOS ? "shortcuts.platform.macOS" : OperatingSystem.IsWindows() ? "shortcuts.platform.windows" : "shortcuts.platform.other"];

    /// <summary>What was set aside when the shortcuts were read (a settings file from elsewhere, an older version).</summary>
    public string IssuesText => string.Join("\n", _map.Issues.Select(Describe));

    public bool HasIssues => _map.Issues.Count > 0;

    // ---- Recording a gesture -----------------------------------------------------------------

    /// <summary>The action a gesture is being recorded for (null: none).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCapturing), nameof(CaptureTitle))]
    public partial ShortcutRow? Capturing { get; private set; }

    public bool IsCapturing => Capturing is not null;

    public string CaptureTitle => Capturing is { } row ? _localizer.Format("shortcuts.capture.title", ("action", row.Name)) : string.Empty;

    /// <summary>Why the gesture just pressed cannot be used (empty: nothing to say).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCaptureError))]
    public partial string CaptureError { get; private set; } = string.Empty;

    public bool HasCaptureError => CaptureError.Length > 0;

    /// <summary>A gesture pressed that another action answers: waiting for "Cancel" or "Reassign".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflict))]
    public partial string ConflictText { get; private set; } = string.Empty;

    public bool HasConflict => ConflictText.Length > 0;

    private ShortcutGesture? _pending;

    [RelayCommand]
    private void StartCapture(ShortcutRow? row)
    {
        if (row is null)
        {
            return;
        }

        CancelCapture();
        Capturing = row;
        _shortcuts.IsCapturing = true;
    }

    /// <summary>Escape, or the "Cancel" button: nothing changes.</summary>
    [RelayCommand]
    private void CancelCapture()
    {
        Capturing = null;
        _pending = null;
        CaptureError = string.Empty;
        ConflictText = string.Empty;
        _shortcuts.IsCapturing = false;
    }

    /// <summary>A key pressed while recording (Ctrl+R, F5, Delete…). Escape cancels; a modifier alone waits for the rest.</summary>
    public void CaptureKey(Avalonia.Input.Key key, Avalonia.Input.KeyModifiers modifiers)
    {
        if (Capturing is null || HasConflict)
        {
            return;
        }

        if (key == Avalonia.Input.Key.Escape && modifiers == Avalonia.Input.KeyModifiers.None)
        {
            CancelCapture();
            return;
        }

        if (ShortcutRules.IsModifier(key))
        {
            CaptureError = _localizer["shortcuts.problem.ModifierOnly"];
            return;
        }

        // A printable key alone (or with Shift) is taken by what it types, which comes next.
        var command = (modifiers & (Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Alt | Avalonia.Input.KeyModifiers.Meta)) != 0;
        if (!command && ShortcutRules.IsPrintable(key))
        {
            return;
        }

        Offer(ShortcutGesture.ForKey(key, modifiers));
    }

    /// <summary>A character typed while recording (it may need Shift, AltGr or a dead key).</summary>
    public void CaptureText(string text)
    {
        if (Capturing is not null && !HasConflict && !string.IsNullOrEmpty(text))
        {
            Offer(ShortcutGesture.ForCharacter(text));
        }
    }

    private void Offer(ShortcutGesture gesture)
    {
        var row = Capturing!;
        if (ShortcutRules.Problem(gesture) is { } problem)
        {
            CaptureError = _localizer[$"shortcuts.problem.{problem}"];
            return;
        }

        if (_map.GesturesOf(row.Action.Id).Contains(gesture))
        {
            CaptureError = _localizer["shortcuts.problem.Already"];
            return;
        }

        var others = _map.ConflictsWith(row.Action, gesture);
        if (others.Count > 0)
        {
            _pending = gesture;
            CaptureError = string.Empty;
            ConflictText = _localizer.Format(
                "shortcuts.conflict",
                ("gesture", _shortcuts.Show(gesture)),
                ("other", string.Join(", ", others.Select(o => _localizer[o.LabelKey]))),
                ("action", row.Name));
            return;
        }

        Apply(_map.With(row.Action, [.. _map.GesturesOf(row.Action.Id), gesture]));
        CancelCapture();
    }

    /// <summary>Gives the gesture to this action and takes it from the other ones (said beforehand).</summary>
    [RelayCommand]
    private void Reassign()
    {
        if (Capturing is not { } row || _pending is not { } gesture)
        {
            return;
        }

        var map = _map;
        foreach (var other in map.ConflictsWith(row.Action, gesture))
        {
            map = map.With(other, [.. map.GesturesOf(other.Id).Where(g => g != gesture)]);
        }

        Apply(map.With(row.Action, [.. map.GesturesOf(row.Action.Id), gesture]));
        CancelCapture();
    }

    // ---- Removing and resetting --------------------------------------------------------------

    [RelayCommand]
    private void RemoveGesture(ShortcutGestureChip? chip)
    {
        if (chip is not null)
        {
            Apply(_map.With(chip.Row.Action, [.. _map.GesturesOf(chip.Row.Action.Id).Where(g => g != chip.Gesture)]));
        }
    }

    /// <summary>Back to the gestures by default for one action; one that another action took since is taken back from it.</summary>
    [RelayCommand]
    private void ResetAction(ShortcutRow? row)
    {
        if (row is null)
        {
            return;
        }

        var map = _map;
        foreach (var gesture in row.Action.DefaultGestures)
        {
            foreach (var other in map.ConflictsWith(row.Action, gesture))
            {
                map = map.With(other, [.. map.GesturesOf(other.Id).Where(g => g != gesture)]);
            }
        }

        Apply(map.With(row.Action, row.Action.DefaultGestures));
    }

    /// <summary>"Reset all shortcuts…" asks first, in the page: the question and its two answers.</summary>
    [ObservableProperty]
    public partial bool IsConfirmingReset { get; private set; }

    [RelayCommand]
    private void AskResetAll() => IsConfirmingReset = true;

    [RelayCommand]
    private void CancelResetAll() => IsConfirmingReset = false;

    [RelayCommand]
    private void ResetAll()
    {
        IsConfirmingReset = false;
        Apply(ShortcutMap.Defaults);
    }

    private void Apply(ShortcutMap map)
    {
        _map = map;
        _update(p => p with { Shortcuts = map.ToOverrides() });
        Refresh();
    }

    // ---- The list ----------------------------------------------------------------------------

    partial void OnSearchChanged(string value) => Filter();

    partial void OnSelectedCategoryChanged(ShortcutCategoryOption value) => Filter();

    private void Refresh()
    {
        foreach (var row in Rows)
        {
            var gestures = _map.GesturesOf(row.Action.Id);
            row.Gestures.Clear();
            foreach (var gesture in gestures)
            {
                var text = _shortcuts.Show(gesture);
                row.Gestures.Add(new ShortcutGestureChip(row, gesture, text, _localizer.Format("shortcuts.remove", ("gesture", text), ("action", row.Name))));
            }

            var state = _map.StateOf(row.Action);
            row.IsChanged = state != ShortcutState.Default;
            row.StateText = state switch
            {
                ShortcutState.Disabled => _localizer["shortcuts.state.disabled"],
                ShortcutState.Changed => _localizer["shortcuts.state.changed"],
                _ => string.Empty,
            };
            if (!_shortcuts.CharacterShortcuts && gestures.Any(g => g.IsCharacter))
            {
                row.StateText = (row.StateText + " " + _localizer["shortcuts.state.characterOff"]).Trim();
            }

            row.CanAdd = gestures.Count < ShortcutMap.MaxGesturesPerAction;
            row.AddName = _localizer.Format("shortcuts.add.name", ("action", row.Name));
            row.ResetName = _localizer.Format("shortcuts.reset.name", ("action", row.Name));
        }

        OnPropertyChanged(nameof(IssuesText));
        OnPropertyChanged(nameof(HasIssues));
        Filter();
    }

    private void Filter()
    {
        var words = (Search ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var row in Rows)
        {
            var texts = row.Gestures.Select(g => g.Text).Append(row.Name).Append(row.Category).ToList();
            row.IsVisible = (SelectedCategory.Category is not { } category || row.Action.Category == category)
                && words.All(w => texts.Any(t => Compare.IndexOf(t, w, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0));
        }
    }

    private string Describe(ShortcutIssue issue)
    {
        var name = ShortcutRegistry.Find(issue.Action) is { } action ? _localizer[action.LabelKey] : issue.Action;
        var other = issue.Other is { } id && ShortcutRegistry.Find(id) is { } o ? _localizer[o.LabelKey] : string.Empty;
        return _localizer.Format($"shortcuts.issue.{issue.Kind}", ("action", name), ("other", other), ("gesture", issue.Gesture ?? string.Empty));
    }
}

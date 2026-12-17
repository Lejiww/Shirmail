// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using Avalonia.Input;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Shortcuts;

/// <summary>
/// The shortcuts in force: the map built from the preferences, followed as they change (no restart). Windows ask it
/// which action a press runs; the command bar, the menus and the tooltips ask it which gestures to show, so that every
/// place says the same. While a gesture is being recorded in the settings, nothing runs.
/// </summary>
public sealed class ShortcutService : INotifyPropertyChanged
{
    private readonly PreferencesSession _session;
    private readonly Localizer _localizer;
    private IReadOnlyList<Application.Preferences.ShortcutOverride>? _built;

    public ShortcutService(PreferencesSession session, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _localizer = localizer;
        Map = ShortcutMap.Build(session.Current.Shortcuts);
        _built = session.Current.Shortcuts;
        session.Changed += (_, _) => Refresh();
        localizer.PropertyChanged += (_, _) => Raise();
        ShortcutTips.Shared.Use(this);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The gestures beside the actions in menus: <c>{Binding Shortcuts.Menu[list.archive]}</c>.</summary>
    public ShortcutMenuGestures Menu => _menu ??= new ShortcutMenuGestures(this);

    private ShortcutMenuGestures? _menu;

    public ShortcutMap Map { get; private set; }

    /// <summary>Single-character shortcuts answer (WCAG 2.1.4: they can be turned off).</summary>
    public bool CharacterShortcuts => _session.Current.CharacterShortcuts;

    /// <summary>A gesture is being recorded: presses are not shortcuts.</summary>
    public bool IsCapturing { get; set; }

    public static bool IsMacOS => OperatingSystem.IsMacOS();

    /// <summary>The first gesture of an action as shown (empty when it has none), e.g. for a tooltip: <c>{Binding Shortcuts[mail.reply]}</c>.</summary>
    public string this[string action] => Display(action);

    /// <summary>Every gesture of an action as shown, separated by commas.</summary>
    public string Display(string action) =>
        string.Join(", ", Map.GesturesOf(action).Where(g => CharacterShortcuts || !g.IsCharacter).Select(Show));

    /// <summary>One gesture as shown, with the names of the keys in the language shown.</summary>
    public string Show(ShortcutGesture gesture) => gesture.Display(IsMacOS, KeyName);

    private string? KeyName(string key) => _localizer.HasReferenceKey($"keys.{key}") ? _localizer[$"keys.{key}"] : null;

    /// <summary>The gesture shown beside an action in a menu (the first one a menu can show), or null.</summary>
    public KeyGesture? MenuGesture(string action) =>
        Map.GesturesOf(action).Where(g => CharacterShortcuts || !g.IsCharacter).Select(g => g.MenuGesture()).FirstOrDefault(g => g is not null);

    /// <summary>"{name} ({gesture})" for a tooltip, or the name alone when the action has no shortcut.</summary>
    public string Tip(string nameKey, string action)
    {
        var name = _localizer[nameKey];
        var gesture = Display(action);

        // A long tooltip says where its shortcut goes ("…{shortcut}\n\n…"); a short one gets it at the end.
        if (name.Contains("{shortcut}", StringComparison.Ordinal))
        {
            return name.Replace("{shortcut}", gesture.Length == 0 ? string.Empty : _localizer.Format("shortcuts.tip.inline", ("gesture", gesture)), StringComparison.Ordinal);
        }

        return gesture.Length == 0 ? name : _localizer.Format("shortcuts.tip", ("action", name), ("gesture", gesture));
    }

    /// <summary>
    /// Runs the action of a press where <paramref name="active"/> says which scopes are live, through its command
    /// (unavailable: nothing runs, but the press is used). False when no action answers it.
    /// </summary>
    public bool TryRun(ShortcutGesture gesture, object target, Func<ShortcutScope, bool> active, bool repeated)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsCapturing || (gesture.IsCharacter && !CharacterShortcuts) || Map.Find(gesture, active) is not { } action)
        {
            return false;
        }

        if (repeated && action.Destructive)
        {
            // A key held down archives or deletes one message, not the whole list.
            return true;
        }

        if (action.Resolve(target) is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }

        return true;
    }

    private void Refresh()
    {
        if (!ReferenceEquals(_built, _session.Current.Shortcuts))
        {
            _built = _session.Current.Shortcuts;
            Map = ShortcutMap.Build(_built);
        }

        Raise();
    }

    private void Raise()
    {
        _menu?.Raise();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Map)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CharacterShortcuts)));
    }
}

/// <summary>The gesture of each action as a menu shows it, by the action's identifier.</summary>
public sealed class ShortcutMenuGestures(ShortcutService shortcuts) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public KeyGesture? this[string action] => shortcuts.MenuGesture(action);

    internal void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
}

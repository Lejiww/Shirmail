// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Shirmail.Desktop.Shortcuts;

/// <summary>
/// Listens to one window (or one view) for the shortcuts of its scopes. A key with Ctrl, Alt or the system key, or a key
/// that types nothing (F5, Delete), is read when it goes down; a character is read when it is typed, after the keyboard
/// layout, dead keys and input methods made it. A text field keeps what it handles (typing, selecting, the clipboard,
/// undo), and a character typed in it is never a shortcut. Each press runs at most one action; a key held down repeats
/// only actions that destroy nothing.
/// </summary>
public sealed class ShortcutInput
{
    private readonly Func<ShortcutService?> _shortcuts;
    private readonly Func<object?> _target;
    private readonly Func<ShortcutScope, bool> _active;
    private readonly Func<bool> _characters;
    private readonly HashSet<PhysicalKey> _held = [];
    private bool _lastDownRepeated;

    private ShortcutInput(Func<ShortcutService?> shortcuts, Func<object?> target, Func<ShortcutScope, bool> active, Func<bool> characters)
    {
        _shortcuts = shortcuts;
        _target = target;
        _active = active;
        _characters = characters;
    }

    /// <summary>
    /// Starts listening on <paramref name="root"/>: <paramref name="target"/> resolves the commands, <paramref name="active"/>
    /// says which scopes are live, <paramref name="characters"/> whether a typed character can be a shortcut right now (not
    /// while a page or a dialog covers the window, for instance). With <paramref name="beforeFields"/>, a key with Ctrl, Alt
    /// or the system key is read before the field that has the focus (a message being written: Ctrl+Enter sends rather
    /// than adding a line).
    /// </summary>
    public static ShortcutInput Attach(InputElement root, Func<ShortcutService?> shortcuts, Func<object?> target, Func<ShortcutScope, bool> active, Func<bool>? characters = null, bool beforeFields = false)
    {
        ArgumentNullException.ThrowIfNull(root);
        var input = new ShortcutInput(shortcuts, target, active, characters ?? (() => true));
        root.AddHandler(InputElement.KeyDownEvent, input.OnKeyDown, beforeFields ? RoutingStrategies.Tunnel : RoutingStrategies.Bubble);
        root.AddHandler(InputElement.KeyUpEvent, input.OnKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(InputElement.TextInputEvent, input.OnTextInput, RoutingStrategies.Bubble);
        if (root is Window top)
        {
            top.Deactivated += (_, _) => input._held.Clear();
        }

        return input;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        _lastDownRepeated = !_held.Add(e.PhysicalKey) && e.PhysicalKey != PhysicalKey.None;
        if (e.Handled || _target() is not { } target)
        {
            return;
        }

        var command = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0;
        if ((!command && ShortcutRules.IsPrintable(e.Key)) || ShortcutRules.IsModifier(e.Key))
        {
            // Typed: it comes back as text, unless a field takes it.
            return;
        }

        e.Handled = _shortcuts()?.TryRun(ShortcutGesture.ForKey(e.Key, e.KeyModifiers), target, _active, _lastDownRepeated) == true;
    }

    private void OnKeyUp(object? sender, KeyEventArgs e) => _held.Remove(e.PhysicalKey);

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Handled || e.Source is TextBox || e.Text is not { Length: > 0 and <= 2 } text || !_characters() || _target() is not { } target)
        {
            return;
        }

        e.Handled = _shortcuts()?.TryRun(ShortcutGesture.ForCharacter(text), target, _active, _lastDownRepeated) == true;
    }
}

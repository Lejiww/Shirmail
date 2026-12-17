// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Avalonia.Input;

namespace Shirmail.Desktop.Shortcuts;

/// <summary>
/// What starts an action: a <b>character</b> typed outside any text field (<c>e</c>, <c>?</c>, <c>/</c>), as the keyboard
/// layout produces it (Shift, AltGr, dead keys and input methods included), or a <b>key</b> with modifiers
/// (<c>Ctrl+R</c>, <c>F5</c>, <c>Delete</c>), by the key itself. A printable key without Ctrl, Alt or the system key is
/// always a character, so that one press never matches twice.
/// </summary>
public readonly record struct ShortcutGesture
{
    private ShortcutGesture(string? character, Key key, KeyModifiers modifiers)
    {
        Character = character;
        Key = key;
        Modifiers = modifiers;
    }

    /// <summary>The character typed (lower case for a letter), or null for a key.</summary>
    public string? Character { get; }

    public Key Key { get; }

    public KeyModifiers Modifiers { get; }

    public bool IsCharacter => Character is not null;

    /// <summary>A single character: case does not matter for a letter (Shift+E is still "e").</summary>
    public static ShortcutGesture ForCharacter(string typed) => new(Fold(typed), Key.None, KeyModifiers.None);

    public static ShortcutGesture ForKey(Key key, KeyModifiers modifiers) => new(null, key, modifiers);

    private static string Fold(string typed) => typed.ToLower(CultureInfo.InvariantCulture);

    /// <summary>The invariant text kept in the preferences: the character itself, or the key as <c>Ctrl+Shift+R</c>.</summary>
    public string Serialize() => Character ?? new KeyGesture(Key, Modifiers).ToString();

    /// <summary>Reads a gesture kept in the preferences or a settings file (null: not one Shirmail can use).</summary>
    public static ShortcutGesture? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 40)
        {
            return null;
        }

        // One character (or one surrogate pair) is a typed character.
        if (text.Length == 1 || (text.Length == 2 && char.IsSurrogatePair(text[0], text[1])))
        {
            var character = ForCharacter(text);
            return ShortcutRules.Problem(character) is null ? character : null;
        }

        try
        {
            var parsed = KeyGesture.Parse(text);
            var gesture = ForKey(parsed.Key, parsed.KeyModifiers);
            return ShortcutRules.Problem(gesture) is null ? gesture : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The gesture as shown to the user: the names of the keys in the language shown (<paramref name="keyName"/>, null
    /// for a key without a translated name), and the symbols of macOS (⌘, ⌥, ⇧, ⌃) there.
    /// </summary>
    public string Display(bool macOS, Func<string, string?>? keyName = null)
    {
        if (Character is { } character)
        {
            return character.ToUpper(CultureInfo.CurrentCulture);
        }

        string Name(string key) => keyName?.Invoke(key) ?? key;
        var key = Key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (Key - Key.D0))).ToString(),
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemMinus => "-",
            Key.OemPlus => "+",
            _ => Name(Key.ToString()),
        };
        if (macOS)
        {
            return (Modifiers.HasFlag(KeyModifiers.Control) ? "⌃" : string.Empty)
                + (Modifiers.HasFlag(KeyModifiers.Alt) ? "⌥" : string.Empty)
                + (Modifiers.HasFlag(KeyModifiers.Shift) ? "⇧" : string.Empty)
                + (Modifiers.HasFlag(KeyModifiers.Meta) ? "⌘" : string.Empty)
                + key;
        }

        var parts = new List<string>(4);
        if (Modifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add(Name("Ctrl"));
        }

        if (Modifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add(Name("Shift"));
        }

        if (Modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add(Name("Alt"));
        }

        if (Modifiers.HasFlag(KeyModifiers.Meta))
        {
            parts.Add(Name("Meta"));
        }

        parts.Add(key);
        return string.Join("+", parts);
    }

    /// <summary>The gesture for a menu (a character shown as its key).</summary>
    public KeyGesture? MenuGesture()
    {
        if (Character is not { } character)
        {
            return new KeyGesture(Key, Modifiers);
        }

        return character.Length == 1 && char.IsAsciiLetter(character[0])
            ? new KeyGesture(Key.A + (char.ToUpperInvariant(character[0]) - 'A'))
            : null;
    }

    public override string ToString() => Serialize();
}

/// <summary>What a gesture cannot be, and why.</summary>
public enum ShortcutProblem
{
    /// <summary>Ctrl, Shift, Alt or the system key alone.</summary>
    ModifierOnly,

    /// <summary>Used by the system or by every text field (Alt+F4, Ctrl+C, Tab…).</summary>
    Reserved,

    /// <summary>A space, a control character or nothing.</summary>
    NotACharacter,
}

/// <summary>The gestures an action cannot take.</summary>
public static class ShortcutRules
{
    private static readonly HashSet<Key> ModifierKeys =
    [
        Key.LeftCtrl, Key.RightCtrl, Key.LeftShift, Key.RightShift, Key.LeftAlt, Key.RightAlt, Key.LWin, Key.RWin,
        Key.System, Key.CapsLock, Key.NumLock, Key.Scroll, Key.ImeProcessed, Key.DeadCharProcessed, Key.None,
    ];

    // Moving around, closing and typing: the keys every window and every field relies on.
    private static readonly HashSet<Key> PlainReserved =
    [
        Key.Escape, Key.Tab, Key.Enter, Key.Space, Key.Back, Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End,
        Key.PageUp, Key.PageDown, Key.Apps, Key.F10, Key.PrintScreen, Key.Pause,
    ];

    /// <summary>Ctrl (⌘ on macOS) with these: the clipboard, selecting, undoing, closing, quitting, in every field and window.</summary>
    private static readonly HashSet<Key> CommandReserved = [Key.C, Key.X, Key.V, Key.A, Key.Y, Key.W, Key.Q, Key.H, Key.M, Key.Tab, Key.Escape, Key.F4, Key.Space];

    public static ShortcutProblem? Problem(ShortcutGesture gesture)
    {
        if (gesture.Character is { } character)
        {
            return character.Length == 0 || character.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ? ShortcutProblem.NotACharacter : null;
        }

        var key = gesture.Key;
        var modifiers = gesture.Modifiers;
        if (ModifierKeys.Contains(key))
        {
            return ShortcutProblem.ModifierOnly;
        }

        var command = modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta);
        if (modifiers.HasFlag(KeyModifiers.Meta) && OperatingSystem.IsWindows())
        {
            // The Windows key belongs to the system.
            return ShortcutProblem.Reserved;
        }

        if ((modifiers & ~KeyModifiers.Shift) == KeyModifiers.None && PlainReserved.Contains(key))
        {
            return ShortcutProblem.Reserved;
        }

        if (command && CommandReserved.Contains(key) && (modifiers & ~(KeyModifiers.Control | KeyModifiers.Meta)) == KeyModifiers.None)
        {
            return ShortcutProblem.Reserved;
        }

        if (modifiers.HasFlag(KeyModifiers.Alt) && key is Key.F4 or Key.Tab or Key.Space or Key.Escape)
        {
            return ShortcutProblem.Reserved;
        }

        if (modifiers.HasFlag(KeyModifiers.Control) && modifiers.HasFlag(KeyModifiers.Alt) && key is Key.Delete)
        {
            return ShortcutProblem.Reserved;
        }

        // A printable key without Ctrl, Alt or the system key types a character: it is kept as that character.
        return !command && !modifiers.HasFlag(KeyModifiers.Alt) && IsPrintable(key) ? ShortcutProblem.NotACharacter : null;
    }

    /// <summary>A key that types a character when pressed alone or with Shift.</summary>
    public static bool IsPrintable(Key key) =>
        key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.Divide
            or >= Key.OemSemicolon and <= Key.OemBackslash or Key.Oem8 or Key.OemClear or Key.Space;

    public static bool IsModifier(Key key) => ModifierKeys.Contains(key);
}

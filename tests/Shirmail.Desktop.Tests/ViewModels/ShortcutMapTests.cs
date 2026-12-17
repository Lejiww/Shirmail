// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using Avalonia.Input;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Shortcuts;

namespace Shirmail.Desktop.Tests.ViewModels;

/// <summary>The registry of actions, the gestures they accept, and the shortcuts kept in the preferences.</summary>
public sealed class ShortcutMapTests
{
    [Fact]
    public void Every_action_has_a_unique_stable_identifier_and_the_defaults_never_clash()
    {
        Assert.Equal(ShortcutRegistry.Actions.Count, ShortcutRegistry.Actions.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(ShortcutMap.Defaults.Issues);
        foreach (var action in ShortcutRegistry.Actions)
        {
            foreach (var gesture in action.DefaultGestures)
            {
                Assert.Empty(ShortcutMap.Defaults.ConflictsWith(action, gesture));
            }
        }

        // The defaults kept from before: Ctrl+K, F1 and ? open the command bar; E archives; Delete deletes.
        Assert.Equal(["Ctrl+K", "F1", "?"], ShortcutMap.Defaults.GesturesOf("app.commandBar").Select(g => g.Serialize()));
        Assert.Equal(["e"], ShortcutMap.Defaults.GesturesOf("list.archive").Select(g => g.Serialize()));
        Assert.Equal(["Delete"], ShortcutMap.Defaults.GesturesOf("list.delete").Select(g => g.Serialize()));
        Assert.Empty(ShortcutMap.Defaults.ToOverrides());
    }

    [Theory]
    [InlineData("e", "e")]
    [InlineData("E", "e")]
    [InlineData("?", "?")]
    [InlineData("é", "é")]
    [InlineData("Ctrl+Shift+R", "Ctrl+Shift+R")]
    [InlineData("F5", "F5")]
    [InlineData("Delete", "Delete")]
    [InlineData("Ctrl+OemComma", "Ctrl+OemComma")]
    public void Gestures_are_read_and_written_the_same_on_every_platform(string text, string kept)
    {
        var gesture = ShortcutGesture.Parse(text);
        Assert.NotNull(gesture);
        Assert.Equal(kept, gesture.Value.Serialize());
        Assert.Equal(gesture, ShortcutGesture.Parse(gesture.Value.Serialize()));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+V")]
    [InlineData("Ctrl+A")]
    [InlineData("Alt+F4")]
    [InlineData("Escape")]
    [InlineData("Tab")]
    [InlineData("LeftCtrl")]
    [InlineData("Shift+E")]
    [InlineData("not a key at all")]
    public void Gestures_that_belong_to_the_system_or_to_typing_are_refused(string text) => Assert.Null(ShortcutGesture.Parse(text));

    [Fact]
    public void A_modifier_alone_and_a_reserved_combination_say_why()
    {
        Assert.Equal(ShortcutProblem.ModifierOnly, ShortcutRules.Problem(ShortcutGesture.ForKey(Key.LeftShift, KeyModifiers.Shift)));
        Assert.Equal(ShortcutProblem.Reserved, ShortcutRules.Problem(ShortcutGesture.ForKey(Key.X, KeyModifiers.Control)));
        Assert.Equal(ShortcutProblem.NotACharacter, ShortcutRules.Problem(ShortcutGesture.ForKey(Key.E, KeyModifiers.None)));
        Assert.Null(ShortcutRules.Problem(ShortcutGesture.ForKey(Key.E, KeyModifiers.Control | KeyModifiers.Alt)));
    }

    [Fact]
    public void Only_the_differences_are_kept_and_a_disabled_action_stays_disabled()
    {
        var archive = ShortcutRegistry.Find("list.archive")!;
        var star = ShortcutRegistry.Find("list.toggleStar")!;
        var map = ShortcutMap.Defaults
            .With(archive, [ShortcutGesture.ForCharacter("x")])
            .With(star, []);

        var kept = map.ToOverrides();
        Assert.Equal(2, kept.Count);
        var read = ShortcutMap.Build(new UserPreferences { Shortcuts = kept }.Normalize().Shortcuts);
        Assert.Empty(read.Issues);
        Assert.Equal(ShortcutState.Changed, read.StateOf(archive));
        Assert.Equal(ShortcutState.Disabled, read.StateOf(star));
        Assert.Equal(ShortcutState.Default, read.StateOf(ShortcutRegistry.Find("mail.reply")!));
        Assert.Same(archive, read.Find(ShortcutGesture.ForCharacter("X"), s => s == ShortcutScope.MessageList));
        Assert.Null(read.Find(ShortcutGesture.ForCharacter("s"), _ => true));
    }

    [Fact]
    public void A_file_with_unknown_actions_bad_keys_or_clashes_keeps_safe_values_and_says_so()
    {
        var map = ShortcutMap.Build(
        [
            new ShortcutOverride("mail.teleport", ["t"]),
            new ShortcutOverride("list.delete", ["Ctrl+C"]),
            new ShortcutOverride("list.archive", ["j"]),
            new ShortcutOverride("list.toggleStar", ["z"]),
        ]);

        Assert.Contains(map.Issues, i => i is { Kind: ShortcutIssueKind.UnknownAction, Action: "mail.teleport" });
        Assert.Contains(map.Issues, i => i is { Kind: ShortcutIssueKind.InvalidGesture, Action: "list.delete", Gesture: "Ctrl+C" });
        Assert.Contains(map.Issues, i => i is { Kind: ShortcutIssueKind.Conflict, Action: "list.archive", Other: "mail.next", Gesture: "j" });
        Assert.Equal(["Delete"], map.GesturesOf("list.delete").Select(g => g.Serialize()));
        Assert.Equal(["e"], map.GesturesOf("list.archive").Select(g => g.Serialize()));
        Assert.Equal(["j"], map.GesturesOf("mail.next").Select(g => g.Serialize()));
        Assert.Equal(["z"], map.GesturesOf("list.toggleStar").Select(g => g.Serialize()));
    }

    [Fact]
    public void A_gesture_may_serve_two_actions_only_in_windows_that_never_meet()
    {
        var ctrlR = ShortcutGesture.ForKey(Key.R, KeyModifiers.Control);
        Assert.Empty(ShortcutMap.Defaults.ConflictsWith(ShortcutRegistry.Find("message.reply")!, ctrlR));
        Assert.Single(ShortcutMap.Defaults.ConflictsWith(ShortcutRegistry.Find("list.archive")!, ctrlR));
        Assert.True(ShortcutRegistry.Overlap(ShortcutScope.Mail, ShortcutScope.MessageList));
        Assert.False(ShortcutRegistry.Overlap(ShortcutScope.MessageWindow, ShortcutScope.Mail));
        Assert.False(ShortcutRegistry.Overlap(ShortcutScope.Compose, ShortcutScope.MessageWindow));
    }

    [Fact]
    public void Preferences_bound_what_they_keep()
    {
        var many = Enumerable.Range(0, 300).Select(i => new ShortcutOverride($"action{i}", ["a", "b", "c", "d", "e", "f"])).ToList();
        many.Add(new ShortcutOverride("bad id!", ["x"]));
        many.Add(new ShortcutOverride("long", [new string('x', 500)]));
        var normalized = new UserPreferences { Shortcuts = many }.Normalize().Shortcuts;
        Assert.Equal(UserPreferences.MaxShortcutOverrides, normalized.Count);
        Assert.All(normalized, s => Assert.True(s.Gestures.Count <= UserPreferences.MaxGesturesPerShortcut));
        Assert.DoesNotContain(normalized, s => s.Action == "bad id!");
        Assert.Empty(new UserPreferences { Shortcuts = null! }.Normalize().Shortcuts);
    }

    [Fact]
    public void Shortcuts_go_through_a_settings_file_within_its_size_and_an_older_file_keeps_the_defaults()
    {
        var map = ShortcutMap.Defaults
            .With(ShortcutRegistry.Find("list.archive")!, [ShortcutGesture.ForCharacter("x"), ShortcutGesture.ForKey(Key.E, KeyModifiers.Control | KeyModifiers.Alt)])
            .With(ShortcutRegistry.Find("list.toggleStar")!, []);
        var preferences = new UserPreferences { Shortcuts = map.ToOverrides(), CharacterShortcuts = false };

        // Every action changed with four gestures still fits the limit of a settings file.
        var full = ShortcutRegistry.Actions.Aggregate(ShortcutMap.Defaults, (m, a) => m.With(a,
            [.. Enumerable.Range(0, 4).Select(i => ShortcutGesture.ForKey(Key.F1 + i, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift))]));
        Assert.True(SettingsBackup.Write(new UserPreferences { Shortcuts = full.ToOverrides() }).Length < SettingsBackup.MaxBytes / 4);

        var bytes = SettingsBackup.Write(preferences);
        var read = SettingsBackup.Read(bytes, new UserPreferences())!;
        Assert.False(read.CharacterShortcuts);
        Assert.Equal(["x", "Ctrl+Alt+E"], read.Shortcuts.Single(s => s.Action == "list.archive").Gestures);
        Assert.Equal([], read.Shortcuts.Single(s => s.Action == "list.toggleStar").Gestures);

        // Written on Windows, read on macOS: the same invariant names.
        var written = Encoding.UTF8.GetString(bytes);
        Assert.True(written.Contains("\"Ctrl+Alt+E\"", StringComparison.Ordinal) || written.Contains("\"Ctrl\\u002BAlt\\u002BE\"", StringComparison.Ordinal), written);

        // A file from an earlier version has no shortcuts: the defaults, single keys on.
        var older = Encoding.UTF8.GetBytes("""{"shirmail":"settings","format":1,"preferences":{"theme":"Dark"}}""");
        var fromOlder = SettingsBackup.Read(older, new UserPreferences())!;
        Assert.Empty(fromOlder.Shortcuts);
        Assert.True(fromOlder.CharacterShortcuts);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Preferences;

namespace Shirmail.Desktop.Shortcuts;

/// <summary>How an action stands against its gestures by default.</summary>
public enum ShortcutState
{
    /// <summary>No preference: the gestures by default.</summary>
    Default,

    /// <summary>Other gestures than by default.</summary>
    Changed,

    /// <summary>No gesture at all: the action is only reached by its button, menu or the command bar.</summary>
    Disabled,
}

/// <summary>Why a preference read back was not applied (the action keeps its gestures by default).</summary>
public enum ShortcutIssueKind
{
    UnknownAction,
    InvalidGesture,
    Conflict,
}

public sealed record ShortcutIssue(ShortcutIssueKind Kind, string Action, string? Other = null, string? Gesture = null);

/// <summary>
/// The gestures of every action: those by default, with the user's changes applied. Built from the preferences, it
/// keeps only what is safe (known actions, usable gestures, no two actions on one gesture where they can meet) and says
/// what it set aside. Immutable: a change gives a new map.
/// </summary>
public sealed class ShortcutMap
{
    public const int MaxGesturesPerAction = 4;

    private readonly Dictionary<string, IReadOnlyList<ShortcutGesture>> _gestures;

    private ShortcutMap(Dictionary<string, IReadOnlyList<ShortcutGesture>> gestures, IReadOnlyList<ShortcutIssue> issues)
    {
        _gestures = gestures;
        Issues = issues;
    }

    public static ShortcutMap Defaults { get; } = Build([]);

    /// <summary>What was set aside when the map was built from the preferences.</summary>
    public IReadOnlyList<ShortcutIssue> Issues { get; }

    public IReadOnlyList<ShortcutGesture> GesturesOf(string action) => _gestures.GetValueOrDefault(action) ?? [];

    public ShortcutState StateOf(ShortcutAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var gestures = GesturesOf(action.Id);
        return gestures.Count == 0 && action.DefaultGestures.Count > 0 ? ShortcutState.Disabled
            : gestures.SequenceEqual(action.DefaultGestures) ? ShortcutState.Default
            : ShortcutState.Changed;
    }

    /// <summary>The actions other than <paramref name="action"/> that answer <paramref name="gesture"/> where it does.</summary>
    public IReadOnlyList<ShortcutAction> ConflictsWith(ShortcutAction action, ShortcutGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(action);
        return [.. ShortcutRegistry.Actions.Where(a => a.Id != action.Id && ShortcutRegistry.Overlap(a.Scope, action.Scope) && GesturesOf(a.Id).Contains(gesture))];
    }

    /// <summary>The action a press runs where the given scopes are active, if any.</summary>
    public ShortcutAction? Find(ShortcutGesture gesture, Func<ShortcutScope, bool> active)
    {
        ArgumentNullException.ThrowIfNull(active);
        return ShortcutRegistry.Actions.FirstOrDefault(a => active(a.Scope) && GesturesOf(a.Id).Contains(gesture));
    }

    /// <summary>A copy where <paramref name="action"/> has these gestures (the others unchanged).</summary>
    public ShortcutMap With(ShortcutAction action, IReadOnlyList<ShortcutGesture> gestures)
    {
        ArgumentNullException.ThrowIfNull(action);
        var copy = new Dictionary<string, IReadOnlyList<ShortcutGesture>>(_gestures, StringComparer.Ordinal)
        {
            [action.Id] = [.. gestures.Distinct().Take(MaxGesturesPerAction)],
        };
        return new ShortcutMap(copy, []);
    }

    /// <summary>The differences from the gestures by default, as the preferences keep them.</summary>
    public IReadOnlyList<ShortcutOverride> ToOverrides() =>
    [
        .. ShortcutRegistry.Actions
            .Where(a => StateOf(a) != ShortcutState.Default)
            .Select(a => new ShortcutOverride(a.Id, [.. GesturesOf(a.Id).Select(g => g.Serialize())])),
    ];

    /// <summary>
    /// The map of these preferences. An unknown action is ignored; an action with a gesture that cannot be used, or that
    /// another action answers where they meet, keeps its gestures by default; each case is reported.
    /// </summary>
    public static ShortcutMap Build(IReadOnlyList<ShortcutOverride>? overrides)
    {
        var issues = new List<ShortcutIssue>();
        var gestures = ShortcutRegistry.Actions.ToDictionary(a => a.Id, a => a.DefaultGestures, StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in overrides ?? [])
        {
            if (entry?.Action is null || ShortcutRegistry.Find(entry.Action) is not { } action)
            {
                issues.Add(new ShortcutIssue(ShortcutIssueKind.UnknownAction, entry?.Action ?? string.Empty));
                continue;
            }

            var parsed = (entry.Gestures ?? []).Select(g => (Text: g, Gesture: ShortcutGesture.Parse(g))).ToList();
            if (parsed.FirstOrDefault(p => p.Gesture is null) is { Text: { } bad } && parsed.Any(p => p.Gesture is null))
            {
                issues.Add(new ShortcutIssue(ShortcutIssueKind.InvalidGesture, action.Id, Gesture: bad));
                continue;
            }

            gestures[action.Id] = [.. parsed.Select(p => p.Gesture!.Value).Distinct().Take(MaxGesturesPerAction)];
            changed.Add(action.Id);
        }

        // Two actions on one gesture where they meet: the changed ones go back to their gestures by default until none
        // is left (the gestures by default never clash, so this ends).
        while (true)
        {
            var clash = ShortcutRegistry.Actions
                .SelectMany(a => gestures[a.Id].Select(g => (Action: a, Gesture: g)))
                .SelectMany(x => ShortcutRegistry.Actions
                    .Where(b => b.Id != x.Action.Id && ShortcutRegistry.Overlap(b.Scope, x.Action.Scope) && gestures[b.Id].Contains(x.Gesture))
                    .Select(b => (x.Action, Other: b, x.Gesture)))
                .FirstOrDefault(c => changed.Contains(c.Action.Id));
            if (clash.Action is null)
            {
                break;
            }

            issues.Add(new ShortcutIssue(ShortcutIssueKind.Conflict, clash.Action.Id, clash.Other.Id, clash.Gesture.Serialize()));
            gestures[clash.Action.Id] = clash.Action.DefaultGestures;
            changed.Remove(clash.Action.Id);
        }

        return new ShortcutMap(gestures, issues);
    }
}

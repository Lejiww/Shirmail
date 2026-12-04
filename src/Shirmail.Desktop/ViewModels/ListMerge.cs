// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// Brings a displayed list up to date with as few changes as possible: rows whose key is still there
/// keep their instance (and so their container, selection and scroll position); only the rows that
/// appeared, moved or disappeared raise a change.
/// </summary>
internal static class ListMerge
{
    /// <param name="target">The list shown.</param>
    /// <param name="desired">What the list must show, in order (duplicate keys are ignored).</param>
    /// <param name="keyOfItem">Identity of a shown row.</param>
    /// <param name="keyOf">Identity of a wanted entry.</param>
    /// <param name="create">Builds the row of a new entry.</param>
    /// <param name="reuse">Updates a kept row from its entry; false when the row must be rebuilt.</param>
    public static void Apply<TItem, TSource, TKey>(
        ObservableCollection<TItem> target,
        IReadOnlyList<TSource> desired,
        Func<TItem, TKey> keyOfItem,
        Func<TSource, TKey> keyOf,
        Func<TSource, TItem> create,
        Func<TItem, TSource, bool> reuse)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);

        var wanted = new HashSet<TKey>();
        var entries = new List<TSource>(desired.Count);
        foreach (var entry in desired)
        {
            if (wanted.Add(keyOf(entry)))
            {
                entries.Add(entry);
            }
        }

        // Rows that disappeared, from the end so indexes stay valid.
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(keyOfItem(target[i])))
            {
                target.RemoveAt(i);
            }
        }

        var shown = new HashSet<TKey>();
        foreach (var item in target)
        {
            shown.Add(keyOfItem(item));
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var key = keyOf(entry);
            if (i < target.Count && EqualityComparer<TKey>.Default.Equals(keyOfItem(target[i]), key))
            {
                Keep(target, i, entry, create, reuse);
                continue;
            }

            if (shown.Contains(key))
            {
                // Moved (a conversation that received a message): the kept rows after i hold it.
                var from = i + 1;
                while (!EqualityComparer<TKey>.Default.Equals(keyOfItem(target[from]), key))
                {
                    from++;
                }

                target.Move(from, i);
                Keep(target, i, entry, create, reuse);
            }
            else
            {
                target.Insert(i, create(entry));
            }
        }

        while (target.Count > entries.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private static void Keep<TItem, TSource>(ObservableCollection<TItem> target, int index, TSource entry, Func<TSource, TItem> create, Func<TItem, TSource, bool> reuse)
    {
        if (!reuse(target[index], entry))
        {
            target[index] = create(entry);
        }
    }
}

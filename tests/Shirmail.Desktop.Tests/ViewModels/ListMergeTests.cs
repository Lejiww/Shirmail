// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.ViewModels;

public sealed class ListMergeTests
{
    private sealed class Row(int key, string text)
    {
        public int Key { get; } = key;

        public string Text { get; set; } = text;
    }

    private static (ObservableCollection<Row> List, List<NotifyCollectionChangedAction> Changes) Rows(params int[] keys)
    {
        var list = new ObservableCollection<Row>(keys.Select(k => new Row(k, $"v{k}")));
        var changes = new List<NotifyCollectionChangedAction>();
        list.CollectionChanged += (_, e) => changes.Add(e.Action);
        return (list, changes);
    }

    private static void Merge(ObservableCollection<Row> list, params (int Key, string Text)[] wanted) =>
        ListMerge.Apply(list, wanted, r => r.Key, w => w.Key, w => new Row(w.Key, w.Text), (r, w) =>
        {
            r.Text = w.Text;
            return true;
        });

    [Fact]
    public void Unchanged_rows_keep_their_instance_and_raise_nothing()
    {
        var (list, changes) = Rows(3, 2, 1);
        var before = list.ToList();

        Merge(list, (3, "v3"), (2, "changed"), (1, "v1"));

        Assert.Equal(before, list);
        Assert.Equal("changed", list[1].Text);
        Assert.Empty(changes);
    }

    [Fact]
    public void A_new_row_at_the_top_is_one_insertion()
    {
        var (list, changes) = Rows(3, 2, 1);
        var kept = list.ToList();

        Merge(list, (4, "v4"), (3, "v3"), (2, "v2"), (1, "v1"));

        Assert.Equal([4, 3, 2, 1], list.Select(r => r.Key));
        Assert.Equal(kept, list.Skip(1));
        Assert.Equal([NotifyCollectionChangedAction.Add], changes);
    }

    [Fact]
    public void Rows_move_disappear_and_are_rebuilt_when_asked()
    {
        var (list, changes) = Rows(4, 3, 2, 1);
        var two = list[2];

        // 2 received a reply (moves up), 3 was deleted.
        Merge(list, (2, "v2"), (4, "v4"), (1, "v1"));
        Assert.Equal([2, 4, 1], list.Select(r => r.Key));
        Assert.Same(two, list[0]);
        Assert.Equal([NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Move], changes);

        ListMerge.Apply(list, [1], r => r.Key, k => k, k => new Row(k, "new"), (_, _) => false);
        Assert.Equal("new", Assert.Single(list).Text);
    }

    [Fact]
    public void Duplicate_keys_are_shown_once()
    {
        var (list, _) = Rows();

        Merge(list, (1, "a"), (1, "b"), (2, "c"));

        Assert.Equal([1, 2], list.Select(r => r.Key));
        Assert.Equal("a", list[0].Text);
    }
}

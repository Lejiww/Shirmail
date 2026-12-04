// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Infrastructure.Platform;

namespace Shirmail.Infrastructure.Tests.Platform;

/// <summary>One Shirmail per data directory; launching it again asks the running one for its window.</summary>
public sealed class SingleInstanceTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "shirmail-instance-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void A_second_one_is_refused_until_the_first_ends()
    {
        var first = SingleInstance.TryAcquire(_root);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(_root));

        first.Dispose();
        using var next = SingleInstance.TryAcquire(_root);
        Assert.NotNull(next);
    }

    [Fact]
    public void Two_data_directories_do_not_know_each_other()
    {
        using var first = SingleInstance.TryAcquire(Path.Combine(_root, "a"));
        using var second = SingleInstance.TryAcquire(Path.Combine(_root, "b"));
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(SingleInstance.PipeName(Path.Combine(_root, "a")), SingleInstance.PipeName(Path.Combine(_root, "b")));
        Assert.Equal(SingleInstance.PipeName(_root), SingleInstance.PipeName(_root + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void A_new_launch_asks_the_running_one_for_its_window_each_time()
    {
        using var running = SingleInstance.TryAcquire(_root);
        Assert.NotNull(running);
        using var asked = new SemaphoreSlim(0);
        running.OnRequested(() => asked.Release());

        // The launch finds the place taken, signals, and gets nothing to run.
        Assert.Null(SingleInstance.Acquire(_root, activateRunning: true));
        Assert.True(asked.Wait(Wait, TestContext.Current.CancellationToken));
        Assert.True(SingleInstance.TryActivateRunning(_root, Wait));
        Assert.True(asked.Wait(Wait, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_launch_that_comes_before_the_window_exists_is_kept()
    {
        using var running = SingleInstance.TryAcquire(_root);
        Assert.NotNull(running);
        Assert.True(SingleInstance.TryActivateRunning(_root, Wait));

        // The pipe is served again once the request was read: a second connection proves it was.
        Assert.True(SingleInstance.TryActivateRunning(_root, Wait));
        var asked = 0;
        running.OnRequested(() => Interlocked.Increment(ref asked));
        Assert.True(Volatile.Read(ref asked) > 0);
    }

    [Fact]
    public void A_launch_made_by_the_system_leaves_the_running_one_alone()
    {
        using var running = SingleInstance.TryAcquire(_root);
        Assert.NotNull(running);
        var asked = 0;
        running.OnRequested(() => Interlocked.Increment(ref asked));

        Assert.Null(SingleInstance.Acquire(_root, activateRunning: false));
        Thread.Sleep(300);
        Assert.Equal(0, asked);
    }

    [Fact]
    public void Nobody_answers_when_none_runs()
    {
        Assert.False(SingleInstance.TryActivateRunning(_root, TimeSpan.FromMilliseconds(200)));
    }
}

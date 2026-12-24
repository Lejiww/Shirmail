// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Avalonia.Threading;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>What a test leaves running does not take the interface thread from the next one.</summary>
public sealed class TestBenchTests
{
    private static volatile bool _running;

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Work_left_running_does_not_take_the_interface_thread(int round)
    {
        Assert.InRange(round, 1, 6);
        Assert.True(Dispatcher.UIThread.CheckAccess());
        UiHarness.Run(async () =>
        {
            await Task.Delay(20);
            Assert.True(Dispatcher.UIThread.CheckAccess());
        });

        if (!_running)
        {
            // Goes on between the tests, when no dispatcher exists.
            _running = true;
            var end = DateTime.UtcNow.AddSeconds(3);
            for (var i = 0; i < 4; i++)
            {
                _ = Task.Run(() =>
                {
                    while (DateTime.UtcNow < end)
                    {
                        Dispatcher.UIThread.Post(() => { });
                        Thread.Yield();
                    }
                });
            }
        }
    }
}

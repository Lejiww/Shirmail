// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Infrastructure.Platform;

namespace Shirmail.Infrastructure.Tests.Platform;

public sealed class QuitSignalTests
{
    // Never the real event: setting it would end the Shirmail running on this computer.
    private static string TestName() => @"Local\Shirmail.Quit.Test." + Guid.NewGuid().ToString("N");

    [Fact]
    public void Every_Shirmail_waiting_ends_when_the_installer_sets_the_event_and_one_started_meanwhile_too()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(QuitSignal.Create());
            return;
        }

        var name = TestName();
        using var window = QuitSignal.Create(name);
        using var relay = QuitSignal.Create(name);
        using var windowAsked = new ManualResetEventSlim();
        using var relayAsked = new ManualResetEventSlim();
        window!.OnRequested(windowAsked.Set);
        relay!.OnRequested(relayAsked.Set);
        Assert.False(windowAsked.Wait(200, TestContext.Current.CancellationToken));

        using var installer = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        installer.Set();
        Assert.True(windowAsked.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.True(relayAsked.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        // Started while the installer works: ends at once. After it, nothing.
        using var late = QuitSignal.Create(name);
        using var lateAsked = new ManualResetEventSlim();
        late!.OnRequested(lateAsked.Set);
        Assert.True(lateAsked.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        installer.Reset();
        using var after = QuitSignal.Create(name);
        using var afterAsked = new ManualResetEventSlim();
        after!.OnRequested(afterAsked.Set);
        Assert.False(afterAsked.Wait(300, TestContext.Current.CancellationToken));
    }
}

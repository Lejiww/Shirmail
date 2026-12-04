// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Infrastructure.Platform.Notifications;

namespace Shirmail.Infrastructure.Tests.Platform;

/// <summary>
/// Shows a real OS notification. Opt-in (SHIRMAIL_NOTIFY_SMOKE=1) because it is visible on the
/// developer's desktop; it only proves the native call succeeds without throwing.
/// </summary>
public sealed class NotifierSmokeTests
{
    [Fact]
    public void Native_notifier_shows_a_notification_without_throwing()
    {
        if (Environment.GetEnvironmentVariable("SHIRMAIL_NOTIFY_SMOKE") != "1")
        {
            Assert.Skip("Set SHIRMAIL_NOTIFY_SMOKE=1 to display a real notification.");
        }

        var notifier = DesktopNotifierFactory.CreateForCurrentPlatform();
        notifier.Show("Shirmail", "Test notification (smoke test)");
        Thread.Sleep(3000);
        (notifier as IDisposable)?.Dispose();
    }
}

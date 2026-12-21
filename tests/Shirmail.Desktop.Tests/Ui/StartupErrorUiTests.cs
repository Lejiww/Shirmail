// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia.Headless.XUnit;
using Shirmail.Desktop.ViewModels;

namespace Shirmail.Desktop.Tests.Ui;

public sealed class StartupErrorUiTests
{
    [AvaloniaFact]
    public void The_startup_error_goes_once_the_local_data_opens_at_a_new_attempt()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();

        shell.ShowStartupError(new InvalidOperationException());
        Assert.Equal(SyncIndicator.Error, shell.Sync);
        Assert.Equal(harness.Localizer.Format("startup.error", ("type", nameof(InvalidOperationException))), shell.StatusMessage);

        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        shell.ClearStartupError();

        Assert.NotEqual(SyncIndicator.Error, shell.Sync);
        Assert.False(shell.HasStatusMessage);
    }

    [AvaloniaFact]
    public void A_message_shown_after_the_startup_error_is_kept()
    {
        using var harness = new UiHarness();
        var shell = harness.CreateShell();

        shell.ShowStartupError(new InvalidOperationException());
        shell.StatusMessage = "Other";
        shell.ClearStartupError();

        Assert.Equal("Other", shell.StatusMessage);
    }
}

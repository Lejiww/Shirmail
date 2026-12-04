// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// A refresh asked often (each page of a download): at most one runs at a time, and requests made while it runs
/// are merged into a single one that follows. Used on the UI thread.
/// </summary>
internal sealed class CoalescedRefresh(Func<CancellationToken, Task> refresh)
{
    private Task? _running;
    private bool _again;

    /// <summary>Asks for a refresh; returns the refresh that will include it.</summary>
    public Task Request(CancellationToken cancellationToken)
    {
        if (_running is { IsCompleted: false } running)
        {
            _again = true;
            return running;
        }

        _running = RunAsync(cancellationToken);
        return _running;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        do
        {
            _again = false;
            await refresh(cancellationToken);
        }
        while (_again && !cancellationToken.IsCancellationRequested);
    }
}

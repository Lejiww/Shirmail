// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Application.Mail;

/// <summary>
/// Keeps the device from falling asleep while something started must be finished: a phone goes back to sleep a moment
/// after the network woke it up, which would leave an announced message unfetched. A computer does nothing here.
/// </summary>
public interface IDeviceAwake
{
    /// <summary>Awake until the result is disposed, or for <paramref name="atMost"/> if that comes first.</summary>
    IDisposable Hold(TimeSpan atMost);
}

/// <summary>A device that does not fall asleep under a running program.</summary>
public sealed class AlwaysAwake : IDeviceAwake
{
    public static readonly AlwaysAwake Instance = new();

    private AlwaysAwake()
    {
    }

    public IDisposable Hold(TimeSpan atMost) => Nothing.Instance;

    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();

        public void Dispose()
        {
        }
    }
}

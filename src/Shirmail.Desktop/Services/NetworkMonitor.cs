// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net.NetworkInformation;

namespace Shirmail.Desktop.Services;

/// <summary>Tells the shell when the network comes back, so it can synchronize at once.</summary>
public interface INetworkMonitor
{
    event EventHandler? NetworkAvailable;
}

/// <summary><see cref="INetworkMonitor"/> based on the operating system network change events.</summary>
public sealed class SystemNetworkMonitor : INetworkMonitor, IDisposable
{
    public SystemNetworkMonitor()
    {
        NetworkChange.NetworkAvailabilityChanged += OnAvailabilityChanged;
    }

    public event EventHandler? NetworkAvailable;

    public void Dispose() => NetworkChange.NetworkAvailabilityChanged -= OnAvailabilityChanged;

    private void OnAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable)
        {
            NetworkAvailable?.Invoke(this, EventArgs.Empty);
        }
    }
}

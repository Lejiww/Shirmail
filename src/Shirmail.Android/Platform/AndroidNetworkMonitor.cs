// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content;
using Android.Net;
using Shirmail.Desktop.Services;

namespace Shirmail.Android.Platform;

/// <summary>
/// The network in use, as Android announces it: back after a cut, or another one (Wi-Fi to mobile data), whose
/// connections must be made again. The runtime's own events would look at the network every two seconds instead.
/// </summary>
internal sealed class AndroidNetworkMonitor : ConnectivityManager.NetworkCallback, INetworkMonitor
{
    private readonly ConnectivityManager? _connectivity;
    private long? _current;
    private bool _known;

    public AndroidNetworkMonitor(Context context)
    {
        _connectivity = context.GetSystemService(Context.ConnectivityService) as ConnectivityManager;
        try
        {
            _connectivity?.RegisterDefaultNetworkCallback(this);
        }
        catch (Java.Lang.RuntimeException ex)
        {
            // Too many callbacks, or refused: the periodic check remains.
            System.Diagnostics.Trace.TraceWarning("The network is not followed: {0}", ex.GetType().FullName);
        }
    }

    public event EventHandler? NetworkAvailable;

    public override void OnAvailable(Network network)
    {
        ArgumentNullException.ThrowIfNull(network);
        var handle = network.NetworkHandle;
        var changed = _known && _current != handle;
        _known = true;
        _current = handle;
        if (changed)
        {
            NetworkAvailable?.Invoke(this, EventArgs.Empty);
        }
    }

    public override void OnLost(Network network)
    {
        _known = true;
        _current = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                _connectivity?.UnregisterNetworkCallback(this);
            }
            catch (Java.Lang.RuntimeException)
            {
                // Never registered.
            }
        }

        base.Dispose(disposing);
    }
}

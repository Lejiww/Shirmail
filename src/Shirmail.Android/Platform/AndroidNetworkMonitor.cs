// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content;
using Android.Net;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Services;

namespace Shirmail.Android.Platform;

/// <summary>
/// The network in use, as Android announces it: back after a cut, or another one (Wi-Fi to mobile data), whose
/// connections must be made again. It also tells the mail whether there is one, and when it is the one of the phone
/// operator: some phones cut mobile data for the night.
/// The runtime's own events would look at the network every two seconds instead.
/// </summary>
internal sealed class AndroidNetworkMonitor : ConnectivityManager.NetworkCallback, INetworkMonitor
{
    private readonly ConnectivityManager? _connectivity;
    private readonly MailPace _pace;
    private long? _current;
    private bool _known;

    public AndroidNetworkMonitor(Context context, MailPace pace)
    {
        _pace = pace;
        _connectivity = context.GetSystemService(Context.ConnectivityService) as ConnectivityManager;
        if (_connectivity is null)
        {
            return;
        }

        // Android says nothing of a network that is not there. Asked before following it: what it says next is newer.
        pace.HasNetwork = _connectivity.ActiveNetwork is not null;
        // Started without one: the first to come is a network that is back.
        _known = !pace.HasNetwork;
        try
        {
            _connectivity.RegisterDefaultNetworkCallback(this);
        }
        catch (Java.Lang.RuntimeException ex)
        {
            // Too many callbacks, or refused: the periodic check remains, whatever the network.
            pace.HasNetwork = true;
            System.Diagnostics.Trace.TraceWarning("The network is not followed: {0}", ex.GetType().FullName);
        }
    }

    public event EventHandler? NetworkAvailable;

    /// <summary>A network found while Android had announced none: the mail counts on it again.</summary>
    public void Look()
    {
        if (!_pace.HasNetwork && _connectivity?.ActiveNetwork is { } network)
        {
            if (_connectivity.GetNetworkCapabilities(network) is { } capabilities)
            {
                _pace.IsOnMobileData = capabilities.HasTransport(TransportType.Cellular);
            }

            _pace.HasNetwork = true;
        }
    }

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

    /// <summary>Said right after <see cref="OnAvailable"/>, then each time something changes. A VPN has the transports of the network below it.</summary>
    public override void OnCapabilitiesChanged(Network network, NetworkCapabilities networkCapabilities)
    {
        ArgumentNullException.ThrowIfNull(networkCapabilities);
        _pace.IsOnMobileData = networkCapabilities.HasTransport(TransportType.Cellular);
        // Said last: nothing is listened to before it is known which network this is.
        _pace.HasNetwork = true;
    }

    public override void OnLost(Network network)
    {
        _known = true;
        _current = null;
        _pace.HasNetwork = false;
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

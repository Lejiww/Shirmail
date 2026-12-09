// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using Android.Content;
using Android.Net;

namespace Shirmail.Android.Platform;

/// <summary>The name servers of the network in use (Wi-Fi, mobile data, VPN), as Android knows them.</summary>
internal static class AndroidNameServers
{
    public static Func<IReadOnlyList<IPAddress>> For(Context context) => () =>
    {
        if (context.GetSystemService(Context.ConnectivityService) is not ConnectivityManager connectivity
            || connectivity.ActiveNetwork is not { } network
            || connectivity.GetLinkProperties(network)?.DnsServers is not { } servers)
        {
            return [];
        }

        var result = new List<IPAddress>();
        foreach (var server in servers)
        {
            // Link-local IPv6 addresses carry their interface ("%wlan0"), which only the system can use.
            if (server.HostAddress is { } text && !text.Contains('%', StringComparison.Ordinal) && IPAddress.TryParse(text, out var address))
            {
                result.Add(address);
            }
        }

        return result;
    };
}

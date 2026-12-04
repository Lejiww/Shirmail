// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Net.Sockets;

namespace Shirmail.Infrastructure.Mail;

/// <summary>
/// HTTP toward addresses found in messages (remote images, unsubscribe links): only public internet
/// addresses, checked on the resolved address at every connection (redirections included), never the
/// computer itself, the local network or reserved ranges; no system proxy, so that the check sees the real
/// destination; no cookie, no credential.
/// </summary>
internal static class PublicInternet
{
    /// <summary>A handler whose every connection goes to a public internet address.</summary>
    public static SocketsHttpHandler CreateHandler(bool allowAutoRedirect, int maxRedirects = 3) => new()
    {
        UseCookies = false,
        UseProxy = false,
        Credentials = null,
        AllowAutoRedirect = allowAutoRedirect,
        MaxAutomaticRedirections = Math.Max(1, maxRedirects),
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = ConnectToPublicAddressAsync,
    };

    /// <summary>
    /// True for an address on the public internet. Refused: loopback, private networks (10/8, 172.16/12,
    /// 192.168/16, fc00::/7), link-local, carrier-grade NAT, benchmarking, documentation, the 6to4 relay
    /// (192.88.99/24), multicast, reserved and unspecified ranges, in IPv4 and IPv6 (IPv4-mapped addresses
    /// included); in IPv6 also the local NAT64 (64:ff9b:1::/48), discard (100::/64) and Teredo (2001::/32) ranges.
    /// </summary>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.Broadcast) || address.Equals(IPAddress.IPv6None))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return !(b[0] is 0 or 10 or 127 || b[0] >= 224
                     || (b[0] == 100 && b[1] is >= 64 and <= 127)
                     || (b[0] == 169 && b[1] == 254)
                     || (b[0] == 172 && b[1] is >= 16 and <= 31)
                     || (b[0] == 192 && b[1] == 168)
                     || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
                     || (b[0] == 192 && b[1] == 88 && b[2] == 99)
                     || (b[0] == 198 && b[1] is 18 or 19)
                     || (b[0] == 198 && b[1] == 51 && b[2] == 100)
                     || (b[0] == 203 && b[1] == 0 && b[2] == 113));
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();

            // NAT64 (64:ff9b::/96) and 6to4 (2002::/16) carry an IPv4 address, which must be public too.
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b.Skip(4).Take(8).All(x => x == 0))
            {
                return IsPublic(new IPAddress(b[12..16]));
            }

            if (b[0] == 0x20 && b[1] == 0x02)
            {
                return IsPublic(new IPAddress(b[2..6]));
            }

            return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
                     || (b[0] & 0xFE) == 0xFC
                     || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)
                     || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)
                     || (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4] == 0x00 && b[5] == 0x01)
                     || (b[0] == 0x01 && b.Skip(1).Take(7).All(x => x == 0))
                     || (b.Take(10).All(x => x == 0) && b[10] == 0 && b[11] == 0));
        }

        return false;
    }

    private static async ValueTask<Stream> ConnectToPublicAddressAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var addresses = IPAddress.TryParse(context.DnsEndPoint.Host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
        var allowed = addresses.Where(IsPublic).ToArray();
        if (allowed.Length == 0)
        {
            throw new HttpRequestException("Connection refused: the host is not on the public internet.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

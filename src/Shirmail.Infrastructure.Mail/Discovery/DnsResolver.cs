// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using DnsClient;

namespace Shirmail.Infrastructure.Mail.Discovery;

/// <summary>
/// The DNS resolver of the discovery (SRV, MX) and of the calendars: the system's name servers, short
/// timeout, cached answers. A computer gives its name servers to the resolver itself. A phone does not
/// (Android has no resolv.conf): its platform gives them, and they change with the network (Wi-Fi, mobile
/// data), so the resolver is made again when they change. With no name server known, there is no
/// resolver, and the lookups that need one are skipped.
/// </summary>
public sealed class DnsResolver
{
    private readonly Func<IReadOnlyList<IPAddress>>? _nameServers;
    private readonly Lock _gate = new();
    private string? _key;
    private ILookupClient? _client;

    /// <param name="nameServers">The name servers of the network in use, given by the platform; null when the resolver finds them.</param>
    public DnsResolver(Func<IReadOnlyList<IPAddress>>? nameServers = null)
    {
        _nameServers = nameServers;
    }

    /// <summary>The resolver for the network in use, or null when no name server is known.</summary>
    public ILookupClient? Current
    {
        get
        {
            if (_nameServers is null)
            {
                lock (_gate)
                {
                    return _client ??= new LookupClient(Options(new LookupClientOptions()));
                }
            }

            IReadOnlyList<IPAddress> servers;
            try
            {
                servers = _nameServers();
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            {
                // The platform could not tell (no network, missing permission): no lookup for now.
                return null;
            }

            if (servers.Count == 0)
            {
                return null;
            }

            var key = string.Join(',', servers);
            lock (_gate)
            {
                if (_client is null || _key != key)
                {
                    _client = new LookupClient(Options(new LookupClientOptions([.. servers])));
                    _key = key;
                }

                return _client;
            }
        }
    }

    private static LookupClientOptions Options(LookupClientOptions options)
    {
        options.Timeout = TimeSpan.FromSeconds(3);
        options.Retries = 1;
        options.UseCache = true;
        options.ThrowDnsErrors = false;
        return options;
    }
}

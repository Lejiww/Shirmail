// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using Shirmail.Infrastructure.Mail.Discovery;

namespace Shirmail.Infrastructure.Tests.Mail;

public sealed class DnsResolverTests
{
    [Fact]
    public void A_computer_resolver_finds_its_name_servers_itself_and_is_made_once()
    {
        var resolver = new DnsResolver();

        Assert.NotNull(resolver.Current);
        Assert.Same(resolver.Current, resolver.Current);
    }

    [Fact]
    public void With_no_name_server_known_there_is_no_resolver()
    {
        Assert.Null(new DnsResolver(() => []).Current);
        Assert.Null(new DnsResolver(() => throw new InvalidOperationException("no network")).Current);
    }

    [Fact]
    public void The_resolver_follows_the_name_servers_of_the_network_in_use()
    {
        IReadOnlyList<IPAddress> servers = [IPAddress.Parse("192.0.2.1")];
        var resolver = new DnsResolver(() => servers);

        var wifi = resolver.Current;
        Assert.NotNull(wifi);
        Assert.Same(wifi, resolver.Current);
        Assert.Equal("192.0.2.1", Assert.Single(wifi.NameServers).Address);

        servers = [IPAddress.Parse("198.51.100.7"), IPAddress.Parse("2001:db8::53")];
        var mobile = resolver.Current;
        Assert.NotNull(mobile);
        Assert.NotSame(wifi, mobile);
        Assert.Equal(2, mobile.NameServers.Count);
    }
}

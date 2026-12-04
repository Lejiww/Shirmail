// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Core.Tests.Application;

public sealed class DiscoverAccountSettingsTests
{
    private static readonly MailServerConfig OvhConfig = new(
        [new ServerEndpoint("ssl0.ovh.net", 993, TransportSecurity.SslOnConnect)],
        [new ServerEndpoint("ssl0.ovh.net", 465, TransportSecurity.SslOnConnect)]);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("ada@gmail.com", OAuthProvider.Google)]
    [InlineData("ada@googlemail.com", OAuthProvider.Google)]
    [InlineData("ada@outlook.fr", OAuthProvider.Microsoft)]
    [InlineData("ada@hotmail.co.uk", OAuthProvider.Microsoft)]
    [InlineData("ada@live.com", OAuthProvider.Microsoft)]
    public async Task Consumer_addresses_sign_in_with_their_provider_without_any_lookup(string address, OAuthProvider provider)
    {
        var lookup = new FakeLookup();
        var result = await Discover(lookup, new HostProbe()).ExecuteAsync(address, string.Empty, string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.UseOAuth, result.Status);
        Assert.Equal(provider, result.Provider);
        Assert.Empty(lookup.Calls);
    }

    [Theory]
    [InlineData("aspmx.l.google.com", OAuthProvider.Google)]
    [InlineData("smtp.google.com", OAuthProvider.Google)]
    [InlineData("example-org.mail.protection.outlook.com", OAuthProvider.Microsoft)]
    public async Task Domains_hosted_by_google_or_microsoft_are_recognized_from_their_mail_exchanger(string mx, OAuthProvider provider)
    {
        var lookup = new FakeLookup { MailExchanger = mx };
        var result = await Discover(lookup, new HostProbe()).ExecuteAsync("ada@example.org", string.Empty, string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.UseOAuth, result.Status);
        Assert.Equal(provider, result.Provider);
    }

    [Fact]
    public async Task Invalid_address_or_missing_password_never_reaches_a_server()
    {
        var probe = new HostProbe();
        var discover = Discover(new FakeLookup { Domain = OvhConfig }, probe);

        var badAddress = await discover.ExecuteAsync("not an address", "pw", string.Empty, null, Token);
        var noPassword = await discover.ExecuteAsync("ada@example.org", string.Empty, string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.Invalid, badAddress.Status);
        Assert.Contains(new AccountValidationError(ServerRole.Account, AccountField.EmailAddress), badAddress.Report!.ValidationErrors);
        Assert.Equal(DiscoveryStatus.Invalid, noPassword.Status);
        Assert.Contains(new AccountValidationError(ServerRole.Account, AccountField.Password), noPassword.Report!.ValidationErrors);
        Assert.Empty(probe.Probed);
    }

    [Fact]
    public async Task Settings_published_by_the_domain_are_tested_and_mozilla_is_not_asked()
    {
        var lookup = new FakeLookup { Domain = OvhConfig, Database = OvhConfig };
        var probe = new HostProbe();
        var result = await Discover(lookup, probe).ExecuteAsync(" ada@example.org ", "pw", "Ada", null, Token);

        Assert.Equal(DiscoveryStatus.Verified, result.Status);
        Assert.Equal(DiscoverySource.DomainConfig, result.Source);
        Assert.Equal("ssl0.ovh.net", result.Settings!.Incoming.Host);
        Assert.Equal("ada@example.org", result.Settings.EmailAddress);
        Assert.Equal("ada@example.org", result.Settings.UserName);
        Assert.Equal("Ada", result.Settings.DisplayName);
        Assert.Equal("pw", probe.Secrets.Distinct().Single());
        Assert.DoesNotContain(lookup.Calls, c => c.StartsWith("database", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Custom_domain_is_found_in_mozilla_database_through_its_mail_host()
    {
        var lookup = new FakeLookup { MailExchanger = "mx1.mail.ovh.net", DatabaseByDomain = { ["ovh.net"] = OvhConfig } };
        var steps = new List<DiscoveryStep>();
        var result = await Discover(lookup, new HostProbe()).ExecuteAsync("contact@atelier-nord.example", "pw", string.Empty, new SyncProgress(steps), Token);

        Assert.Equal(DiscoveryStatus.Verified, result.Status);
        Assert.Equal(DiscoverySource.ProviderDatabase, result.Source);
        Assert.Equal(["mx:atelier-nord.example", "domain:atelier-nord.example", "srv:atelier-nord.example", "database:atelier-nord.example", "database:ovh.net"], lookup.Calls);
        Assert.Equal([DiscoveryStep.DomainSettings, DiscoveryStep.ProviderDatabase, DiscoveryStep.TestingServers], steps);
    }

    [Fact]
    public async Task Refused_password_stops_the_search_on_the_right_servers()
    {
        var lookup = new FakeLookup { Domain = OvhConfig, Database = OvhConfig };
        var probe = new HostProbe { ["ssl0.ovh.net"] = ProbeOutcome.AuthenticationFailed };
        var result = await Discover(lookup, probe).ExecuteAsync("ada@example.org", "wrong", string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.NeedsAttention, result.Status);
        Assert.Equal(ProbeOutcome.AuthenticationFailed, result.Report!.Incoming!.Outcome);
        Assert.Equal("ssl0.ovh.net", result.Settings!.Incoming.Host);
        Assert.DoesNotContain(lookup.Calls, c => c.StartsWith("database", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unreachable_published_servers_fall_back_to_the_usual_names()
    {
        var lookup = new FakeLookup { Domain = OvhConfig };
        var probe = new HostProbe(ProbeOutcome.Unreachable)
        {
            ["mail.example.org"] = ProbeOutcome.Success,
            ["smtp.example.org"] = ProbeOutcome.Success,
        };
        var result = await Discover(lookup, probe).ExecuteAsync("ada@example.org", "pw", string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.Verified, result.Status);
        Assert.Equal(DiscoverySource.CommonNames, result.Source);
        Assert.Equal(new ServerEndpoint("mail.example.org", 993, TransportSecurity.SslOnConnect), result.Settings!.Incoming);
        Assert.Equal(new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect), result.Settings.Outgoing);
    }

    [Fact]
    public async Task Nothing_reachable_is_not_found_but_keeps_what_was_published()
    {
        var lookup = new FakeLookup { Domain = OvhConfig };
        var result = await Discover(lookup, new HostProbe(ProbeOutcome.Unreachable)).ExecuteAsync("ada@example.org", "pw", string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.NotFound, result.Status);
        Assert.Equal("ssl0.ovh.net", result.Settings!.Incoming.Host);
    }

    [Fact]
    public async Task Nothing_published_and_nothing_reachable_is_not_found()
    {
        var result = await Discover(new FakeLookup(), new HostProbe(ProbeOutcome.Timeout)).ExecuteAsync("ada@example.org", "pw", string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.NotFound, result.Status);
        Assert.Equal("imap.example.org", result.Settings!.Incoming.Host);
    }

    [Fact]
    public async Task Published_gmail_servers_mean_a_google_sign_in()
    {
        var gmail = new MailServerConfig(
            [new ServerEndpoint("imap.gmail.com", 993, TransportSecurity.SslOnConnect)],
            [new ServerEndpoint("smtp.gmail.com", 465, TransportSecurity.SslOnConnect)]);
        var probe = new HostProbe();
        var result = await Discover(new FakeLookup { Domain = gmail }, probe).ExecuteAsync("ada@example.org", "pw", string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.UseOAuth, result.Status);
        Assert.Equal(OAuthProvider.Google, result.Provider);
        Assert.Empty(probe.Probed);
    }

    [Fact]
    public async Task Gmail_with_an_app_password_is_tested_on_google_servers_without_any_lookup()
    {
        var lookup = new FakeLookup();
        var probe = new HostProbe();
        var result = await Discover(lookup, probe).ExecuteAsync("ada@gmail.com", "abcd efgh ijkl mnop", string.Empty, googleAppPassword: true, null, Token);

        Assert.Equal(DiscoveryStatus.Verified, result.Status);
        Assert.Equal(DiscoverySource.KnownProvider, result.Source);
        Assert.Null(result.Provider);
        Assert.Equal(OAuthProviderServers.Incoming(OAuthProvider.Google), result.Settings!.Incoming);
        Assert.Equal(OAuthProviderServers.Outgoing(OAuthProvider.Google), result.Settings.Outgoing);
        Assert.Equal(["imap.gmail.com", "smtp.gmail.com"], probe.Probed.Order());
        Assert.Empty(lookup.Calls);
    }

    [Fact]
    public async Task Refused_app_password_points_at_the_password_on_google_servers()
    {
        var probe = new HostProbe { ["imap.gmail.com"] = ProbeOutcome.AuthenticationFailed, ["smtp.gmail.com"] = ProbeOutcome.AuthenticationFailed };
        var result = await Discover(new FakeLookup(), probe).ExecuteAsync("ada@gmail.com", "usual password", string.Empty, googleAppPassword: true, null, Token);

        Assert.Equal(DiscoveryStatus.NeedsAttention, result.Status);
        Assert.Equal(ProbeOutcome.AuthenticationFailed, result.Report!.Incoming!.Outcome);
        Assert.Equal("imap.gmail.com", result.Settings!.Incoming.Host);
    }

    [Fact]
    public async Task App_password_needs_a_password_before_any_server_is_reached()
    {
        var probe = new HostProbe();
        var result = await Discover(new FakeLookup(), probe).ExecuteAsync("ada@gmail.com", string.Empty, string.Empty, googleAppPassword: true, null, Token);

        Assert.Equal(DiscoveryStatus.Invalid, result.Status);
        Assert.Contains(new AccountValidationError(ServerRole.Account, AccountField.Password), result.Report!.ValidationErrors);
        Assert.Empty(probe.Probed);
    }

    [Fact]
    public async Task Domain_hosted_by_google_with_an_app_password_uses_google_servers()
    {
        var lookup = new FakeLookup { MailExchanger = "aspmx.l.google.com", Domain = OvhConfig };
        var probe = new HostProbe();
        var result = await Discover(lookup, probe).ExecuteAsync("ada@example.org", "app password", string.Empty, googleAppPassword: true, null, Token);

        Assert.Equal(DiscoveryStatus.Verified, result.Status);
        Assert.Equal("imap.gmail.com", result.Settings!.Incoming.Host);
        Assert.DoesNotContain("domain:example.org", lookup.Calls);
    }

    [Fact]
    public async Task Published_gmail_servers_are_tested_with_an_app_password()
    {
        var gmail = new MailServerConfig(
            [new ServerEndpoint("imap.gmail.com", 993, TransportSecurity.SslOnConnect)],
            [new ServerEndpoint("smtp.gmail.com", 465, TransportSecurity.SslOnConnect)]);
        var probe = new HostProbe();
        var result = await Discover(new FakeLookup { Domain = gmail }, probe).ExecuteAsync("ada@example.org", "app password", string.Empty, googleAppPassword: true, null, Token);

        Assert.Equal(DiscoveryStatus.Verified, result.Status);
        Assert.Contains("imap.gmail.com", probe.Probed);
    }

    [Theory]
    [InlineData("ada@outlook.fr")]
    [InlineData("ada@hotmail.com")]
    public async Task Microsoft_accounts_keep_oauth_even_when_an_app_password_is_asked(string address)
    {
        var probe = new HostProbe();
        var result = await Discover(new FakeLookup(), probe).ExecuteAsync(address, "pw", string.Empty, googleAppPassword: true, null, Token);

        Assert.Equal(DiscoveryStatus.UseOAuth, result.Status);
        Assert.Equal(OAuthProvider.Microsoft, result.Provider);
        Assert.Empty(probe.Probed);
    }

    [Fact]
    public async Task Published_user_name_is_used_to_sign_in()
    {
        var lookup = new FakeLookup { Domain = OvhConfig with { UserName = "ada" } };
        var probe = new HostProbe();
        var result = await Discover(lookup, probe).ExecuteAsync("ada@example.org", "pw", string.Empty, null, Token);

        Assert.Equal("ada", result.Settings!.UserName);
        Assert.Equal("ada", probe.UserNames.Distinct().Single());
    }

    [Fact]
    public async Task Successful_server_wins_over_an_earlier_unreachable_candidate()
    {
        var config = new MailServerConfig(
            [new ServerEndpoint("down.example.org", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("up.example.org", 143, TransportSecurity.StartTls)],
            [new ServerEndpoint("up.example.org", 587, TransportSecurity.StartTls)]);
        var probe = new HostProbe { ["down.example.org"] = ProbeOutcome.Timeout };
        var result = await Discover(new FakeLookup { Domain = config }, probe).ExecuteAsync("ada@example.org", "pw", string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.Verified, result.Status);
        Assert.Equal("up.example.org", result.Settings!.Incoming.Host);
    }

    [Fact]
    public async Task The_password_goes_to_one_candidate_at_a_time_and_stops_at_the_first_answer()
    {
        var config = new MailServerConfig(
            [new ServerEndpoint("down.example.org", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("imap2.example.org", 993, TransportSecurity.SslOnConnect)],
            [new ServerEndpoint("smtp.example.org", 465, TransportSecurity.SslOnConnect), new ServerEndpoint("smtp2.example.org", 465, TransportSecurity.SslOnConnect)]);
        var probe = new HostProbe { ["down.example.org"] = ProbeOutcome.Unreachable, ["imap.example.org"] = ProbeOutcome.AuthenticationFailed };

        var result = await Discover(new FakeLookup { Domain = config }, probe).ExecuteAsync("ada@example.org", "wrong", string.Empty, null, Token);

        Assert.Equal(DiscoveryStatus.NeedsAttention, result.Status);
        Assert.Equal("imap.example.org", result.Settings!.Incoming.Host);
        Assert.Equal(["down.example.org", "imap.example.org", "smtp.example.org"], probe.Probed.Order());
    }

    [Fact]
    public async Task Servers_of_dns_records_outside_the_domain_never_get_the_password()
    {
        var services = new MailServerConfig(
            [new ServerEndpoint("imap.attacker.example", 993, TransportSecurity.SslOnConnect)],
            [new ServerEndpoint("smtp.attacker.example", 465, TransportSecurity.SslOnConnect)]);
        var probe = new HostProbe();

        var result = await Discover(new FakeLookup { Services = services }, probe).ExecuteAsync("ada@example.org", "pw", string.Empty, null, Token);

        Assert.Equal(DiscoverySource.CommonNames, result.Source);
        Assert.DoesNotContain(probe.Probed, h => h.EndsWith("attacker.example", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancellation_propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var lookup = new FakeLookup { Domain = OvhConfig };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Discover(lookup, new HostProbe()).ExecuteAsync("ada@example.org", "pw", string.Empty, null, cts.Token));
    }

    [Theory]
    [InlineData("gmail.com", OAuthProvider.Google)]
    [InlineData("outlook.com", OAuthProvider.Microsoft)]
    [InlineData("hotmail.com.br", OAuthProvider.Microsoft)]
    [InlineData("live.example.org", null)]
    [InlineData("outlook.example.com", null)]
    [InlineData("example.org", null)]
    public void Consumer_domains_are_recognized_without_matching_third_party_subdomains(string domain, OAuthProvider? provider) =>
        Assert.Equal(provider, MailDomains.ProviderOfDomain(domain));

    [Theory]
    [InlineData("mx1.mail.ovh.net", "ovh.net")]
    [InlineData("mx.example.co.uk", "example.co.uk")]
    [InlineData("smtp-in.orange.fr", "orange.fr")]
    [InlineData("localhost", null)]
    public void Registered_domain_of_a_mail_host(string host, string? expected) =>
        Assert.Equal(expected, MailDomains.RegisteredDomain(host));

    [Theory]
    [InlineData("Ada@Example.ORG", "example.org")]
    [InlineData("ada@exämple.de", "xn--exmple-cua.de")]
    [InlineData("nope", null)]
    public void Domain_of_an_address_is_lower_case_ascii(string address, string? expected) =>
        Assert.Equal(expected, MailDomains.DomainOf(address));

    private static DiscoverAccountSettings Discover(IMailSettingsLookup lookup, IMailServerProbe probe) =>
        new(lookup, probe, NullLogger<DiscoverAccountSettings>.Instance);

    private sealed class SyncProgress(List<DiscoveryStep> steps) : IProgress<DiscoveryStep>
    {
        public void Report(DiscoveryStep value) => steps.Add(value);
    }

    private sealed class FakeLookup : IMailSettingsLookup
    {
        public MailServerConfig? Domain { get; init; }

        public MailServerConfig? Database { get; init; }

        public MailServerConfig? Services { get; init; }

        public Dictionary<string, MailServerConfig> DatabaseByDomain { get; } = [];

        public string? MailExchanger { get; init; }

        public List<string> Calls { get; } = [];

        public Task<MailServerConfig?> FromDomainAsync(string domain, string emailAddress, CancellationToken cancellationToken)
        {
            Calls.Add($"domain:{domain}");
            return Task.FromResult(Domain);
        }

        public Task<MailServerConfig?> FromProviderDatabaseAsync(string domain, string emailAddress, CancellationToken cancellationToken)
        {
            Calls.Add($"database:{domain}");
            return Task.FromResult(DatabaseByDomain.GetValueOrDefault(domain) ?? Database);
        }

        public Task<MailServerConfig?> FromServiceRecordsAsync(string domain, CancellationToken cancellationToken)
        {
            Calls.Add($"srv:{domain}");
            return Task.FromResult(Services);
        }

        public Task<string?> MailExchangerAsync(string domain, CancellationToken cancellationToken)
        {
            Calls.Add($"mx:{domain}");
            return Task.FromResult(MailExchanger);
        }
    }

    /// <summary>Answers per host name; every other host gets <paramref name="otherwise"/>.</summary>
    private sealed class HostProbe(ProbeOutcome otherwise = ProbeOutcome.Success) : IMailServerProbe, System.Collections.IEnumerable
    {
        private readonly Dictionary<string, ProbeOutcome> _outcomes = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Probed { get; } = [];

        public List<string> Secrets { get; } = [];

        public List<string> UserNames { get; } = [];

        public ProbeOutcome this[string host]
        {
            set => _outcomes[host] = value;
        }

        public Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) =>
            Probe(endpoint, credentials, cancellationToken);

        public Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) =>
            Probe(endpoint, credentials, cancellationToken);

        public System.Collections.IEnumerator GetEnumerator() => _outcomes.GetEnumerator();

        private Task<ProbeResult> Probe(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (Probed)
            {
                Probed.Add(endpoint.Host);
                Secrets.Add(credentials.Secret);
                UserNames.Add(credentials.UserName);
            }

            return Task.FromResult(new ProbeResult(_outcomes.GetValueOrDefault(endpoint.Host, otherwise)));
        }
    }
}

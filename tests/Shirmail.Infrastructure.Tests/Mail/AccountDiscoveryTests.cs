// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Mail.Discovery;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>Autoconfig files (domain and Mozilla ISPDB): parsing and the HTTPS fetch, without network.</summary>
public sealed class AccountDiscoveryTests
{
    private const string Ovh = """
        <clientConfig version="1.1">
          <emailProvider id="ovh.net">
            <domain>ovh.net</domain>
            <incomingServer type="pop3">
              <hostname>pop.ovh.net</hostname><port>995</port><socketType>SSL</socketType>
              <authentication>password-cleartext</authentication><username>%EMAILADDRESS%</username>
            </incomingServer>
            <incomingServer type="imap">
              <hostname>imap.%EMAILDOMAIN%</hostname><port>143</port><socketType>STARTTLS</socketType>
              <authentication>password-cleartext</authentication><username>%EMAILLOCALPART%</username>
            </incomingServer>
            <incomingServer type="imap">
              <hostname>ssl0.ovh.net</hostname><port>993</port><socketType>SSL</socketType>
              <authentication>password-cleartext</authentication><username>%EMAILADDRESS%</username>
            </incomingServer>
            <outgoingServer type="smtp">
              <hostname>ssl0.ovh.net</hostname><port>465</port><socketType>SSL</socketType>
              <authentication>password-cleartext</authentication><username>%EMAILADDRESS%</username>
            </outgoingServer>
          </emailProvider>
        </clientConfig>
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Imap_and_smtp_servers_are_read_ssl_first_with_placeholders_expanded()
    {
        var config = AutoconfigParser.Parse(new StringReader(Ovh), "ada@atelier-nord.example");

        Assert.NotNull(config);
        Assert.Equal(
            [new ServerEndpoint("ssl0.ovh.net", 993, TransportSecurity.SslOnConnect), new ServerEndpoint("imap.atelier-nord.example", 143, TransportSecurity.StartTls)],
            config.Incoming);
        Assert.Equal([new ServerEndpoint("ssl0.ovh.net", 465, TransportSecurity.SslOnConnect)], config.Outgoing);
        Assert.Equal("ada@atelier-nord.example", config.UserName);
    }

    [Fact]
    public void Unencrypted_servers_are_never_proposed()
    {
        var plain = Ovh.Replace("<socketType>SSL</socketType>", "<socketType>plain</socketType>", StringComparison.Ordinal)
            .Replace("<socketType>STARTTLS</socketType>", "<socketType>plain</socketType>", StringComparison.Ordinal);

        Assert.Null(AutoconfigParser.Parse(new StringReader(plain), "ada@atelier-nord.example"));
    }

    [Fact]
    public void Document_type_definitions_are_refused()
    {
        const string xxe = """
            <?xml version="1.0"?>
            <!DOCTYPE clientConfig [<!ENTITY host SYSTEM "file:///c:/windows/win.ini">]>
            <clientConfig version="1.1"><emailProvider id="x">
              <incomingServer type="imap"><hostname>&host;</hostname><port>993</port><socketType>SSL</socketType></incomingServer>
              <outgoingServer type="smtp"><hostname>smtp.x.org</hostname><port>465</port><socketType>SSL</socketType></outgoingServer>
            </emailProvider></clientConfig>
            """;

        Assert.Null(AutoconfigParser.Parse(new StringReader(xxe), "ada@x.org"));
    }

    [Theory]
    [InlineData("<html><body>Not found</body></html>")]
    [InlineData("<clientConfig version=\"1.1\"><emailProvider id=\"x\"></emailProvider></clientConfig>")]
    [InlineData("not xml at all")]
    public void Unusable_documents_give_nothing(string body) =>
        Assert.Null(AutoconfigParser.Parse(new StringReader(body), "ada@x.org"));

    [Fact]
    public void Servers_requiring_another_sign_in_method_are_skipped()
    {
        var kerberos = Ovh.Replace("password-cleartext", "GSSAPI", StringComparison.Ordinal);

        Assert.Null(AutoconfigParser.Parse(new StringReader(kerberos), "ada@atelier-nord.example"));
    }

    [Fact]
    public void Servers_offering_only_oauth_are_not_proposed_for_a_password()
    {
        var oauthOnly = Ovh.Replace("password-cleartext", "OAuth2", StringComparison.Ordinal);
        var both = Ovh.Replace("<authentication>password-cleartext</authentication>", "<authentication>OAuth2</authentication><authentication>password-cleartext</authentication>", StringComparison.Ordinal);

        Assert.Null(AutoconfigParser.Parse(new StringReader(oauthOnly), "ada@atelier-nord.example"));
        Assert.NotNull(AutoconfigParser.Parse(new StringReader(both), "ada@atelier-nord.example"));
    }

    [Fact]
    public async Task Domain_configuration_is_fetched_over_https_from_autoconfig_then_well_known()
    {
        var handler = new FakeWeb(uri => uri.Host == "atelier-nord.example" ? (HttpStatusCode.OK, Ovh) : (HttpStatusCode.NotFound, string.Empty));
        var lookup = Lookup(handler);

        var config = await lookup.FromDomainAsync("atelier-nord.example", "ada@atelier-nord.example", Token);

        Assert.NotNull(config);
        Assert.Equal(
            ["https://autoconfig.atelier-nord.example/mail/config-v1.1.xml", "https://atelier-nord.example/.well-known/autoconfig/mail/config-v1.1.xml"],
            handler.Requested.Select(u => u.AbsoluteUri));
    }

    [Fact]
    public async Task Mozilla_database_only_receives_the_domain()
    {
        var handler = new FakeWeb(_ => (HttpStatusCode.OK, Ovh));

        var config = await Lookup(handler).FromProviderDatabaseAsync("ovh.net", "ada@atelier-nord.example", Token);

        Assert.NotNull(config);
        var uri = Assert.Single(handler.Requested);
        Assert.Equal("https://autoconfig.thunderbird.net/v1.1/ovh.net", uri.AbsoluteUri);
        Assert.DoesNotContain("ada", uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Oversized_answers_and_network_failures_give_nothing()
    {
        var huge = Ovh.Replace("<domain>ovh.net</domain>", "<domain>" + new string('x', AutoconfigParser.MaxCharacters) + "</domain>", StringComparison.Ordinal);

        Assert.Null(await Lookup(new FakeWeb(_ => (HttpStatusCode.OK, huge))).FromProviderDatabaseAsync("ovh.net", "ada@atelier-nord.example", Token));
        Assert.Null(await Lookup(new FakeWeb(_ => throw new HttpRequestException("down"))).FromProviderDatabaseAsync("ovh.net", "ada@atelier-nord.example", Token));
    }

    [Fact]
    public async Task Unresponsive_server_is_abandoned_after_the_request_timeout()
    {
        var handler = new FakeWeb(_ => (HttpStatusCode.OK, Ovh)) { Delay = TimeSpan.FromSeconds(30) };
        var lookup = new MailSettingsLookup(new HttpClient(handler), MailSettingsLookup.CreateResolver(), NullLogger<MailSettingsLookup>.Instance, TimeSpan.FromMilliseconds(100));

        Assert.Null(await lookup.FromProviderDatabaseAsync("ovh.net", "ada@atelier-nord.example", Token));
    }

    [Fact]
    public async Task Cancellation_propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Lookup(new FakeWeb(_ => (HttpStatusCode.OK, Ovh))).FromProviderDatabaseAsync("ovh.net", "ada@atelier-nord.example", cts.Token));
    }

    private static MailSettingsLookup Lookup(FakeWeb handler) =>
        new(new HttpClient(handler), MailSettingsLookup.CreateResolver(), NullLogger<MailSettingsLookup>.Instance);

    private sealed class FakeWeb(Func<Uri, (HttpStatusCode Status, string Body)> respond) : HttpMessageHandler
    {
        public List<Uri> Requested { get; } = [];

        public TimeSpan Delay { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!);
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var (status, body) = respond(request.RequestUri!);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/xml"), RequestMessage = request };
        }
    }
}

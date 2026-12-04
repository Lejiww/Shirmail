// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

public sealed class MailKitServerProbeTests
{
    private static readonly MailCredentials Credentials = new("ada", "not-a-real-password");

    private static MailKitServerProbe CreateProbe(double timeoutSeconds = 5) =>
        new(new MailConnectionOptions { ProbeTimeout = TimeSpan.FromSeconds(timeoutSeconds) }, NullLogger<MailKitServerProbe>.Instance);

    [Fact]
    public async Task Closed_port_is_unreachable()
    {
        var endpoint = new ServerEndpoint("127.0.0.1", LocalServer.ClosedPort(), TransportSecurity.SslOnConnect);
        Assert.Equal(ProbeOutcome.Unreachable, (await CreateProbe().ProbeImapAsync(endpoint, Credentials, TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(ProbeOutcome.Unreachable, (await CreateProbe().ProbeSmtpAsync(endpoint, Credentials, TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task Silent_server_times_out()
    {
        await using var server = LocalServer.Silent();
        var endpoint = new ServerEndpoint("127.0.0.1", server.Port, TransportSecurity.StartTls);
        var outcome = (await CreateProbe(timeoutSeconds: 1).ProbeImapAsync(endpoint, Credentials, TestContext.Current.CancellationToken)).Outcome;
        Assert.Equal(ProbeOutcome.Timeout, outcome);
    }

    [Fact]
    public async Task User_cancellation_throws_instead_of_reporting_a_failure()
    {
        await using var server = LocalServer.Silent();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var endpoint = new ServerEndpoint("127.0.0.1", server.Port, TransportSecurity.StartTls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateProbe(30).ProbeSmtpAsync(endpoint, Credentials, cts.Token));
    }

    [Fact]
    public async Task Self_signed_certificate_is_rejected_for_imap_and_smtp()
    {
        using var certificate = LocalServer.CreateSelfSignedCertificate();
        await using var server = LocalServer.SelfSignedTls(certificate);
        var endpoint = new ServerEndpoint("localhost", server.Port, TransportSecurity.SslOnConnect);

        Assert.Equal(ProbeOutcome.CertificateRejected, (await CreateProbe().ProbeImapAsync(endpoint, Credentials, TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(ProbeOutcome.CertificateRejected, (await CreateProbe().ProbeSmtpAsync(endpoint, Credentials, TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task Imap_server_without_starttls_is_refused_and_never_receives_credentials()
    {
        var received = new List<string>();
        await using var server = LocalServer.Scripted(
            "* OK [CAPABILITY IMAP4rev1 AUTH=PLAIN] ready\r\n",
            line =>
            {
                lock (received)
                {
                    received.Add(line);
                }

                var tag = line.Split(' ', 2)[0];
                return line.Contains("CAPABILITY", StringComparison.OrdinalIgnoreCase)
                    ? $"* CAPABILITY IMAP4rev1 AUTH=PLAIN\r\n{tag} OK done\r\n"
                    : $"{tag} BAD unexpected\r\n";
            });
        var endpoint = new ServerEndpoint("127.0.0.1", server.Port, TransportSecurity.StartTls);

        var outcome = (await CreateProbe().ProbeImapAsync(endpoint, Credentials, TestContext.Current.CancellationToken)).Outcome;

        Assert.Equal(ProbeOutcome.TlsUnavailable, outcome);
        lock (received)
        {
            Assert.DoesNotContain(received, l => l.Contains("not-a-real-password", StringComparison.Ordinal) || l.Contains("AUTHENTICATE", StringComparison.OrdinalIgnoreCase) || l.Contains("LOGIN", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task Smtp_server_without_starttls_is_refused()
    {
        await using var server = LocalServer.Scripted(
            "220 test ESMTP\r\n",
            line => line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase)
                ? "250-test\r\n250 AUTH PLAIN LOGIN\r\n"
                : line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase) ? "221 bye\r\n" : "502 no\r\n");
        var endpoint = new ServerEndpoint("127.0.0.1", server.Port, TransportSecurity.StartTls);

        Assert.Equal(ProbeOutcome.TlsUnavailable, (await CreateProbe().ProbeSmtpAsync(endpoint, Credentials, TestContext.Current.CancellationToken)).Outcome);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Mail;

namespace Shirmail.Infrastructure.Tests.Mail;

/// <summary>Checks the SASL exchange actually sent to an IMAP server for tokens and passwords.</summary>
public sealed class OAuthAuthenticationTests
{
    private const string Capabilities = "IMAP4rev1 SASL-IR AUTH=XOAUTH2 AUTH=OAUTHBEARER AUTH=PLAIN";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MailKitServerProbe Probe() =>
        new(new MailConnectionOptions { ProbeTimeout = TimeSpan.FromSeconds(10) }, NullLogger<MailKitServerProbe>.Instance);

    private static (LocalServer Server, ServerEndpoint Endpoint, ConcurrentQueue<string> Received) Start(bool acceptToken)
    {
        var certificate = LocalServer.CreateSelfSignedCertificate();
        var received = new ConcurrentQueue<string>();
        var server = LocalServer.ScriptedTls(certificate, $"* OK [CAPABILITY {Capabilities}] ready\r\n", line =>
        {
            received.Enqueue(line);
            var parts = line.Split(' ', 3);
            var tag = parts[0];
            return parts.Length > 1 ? parts[1].ToUpperInvariant() switch
            {
                "CAPABILITY" => $"* CAPABILITY {Capabilities}\r\n{tag} OK done\r\n",
                "AUTHENTICATE" when acceptToken || !line.Contains("XOAUTH2", StringComparison.Ordinal) => $"{tag} OK [CAPABILITY IMAP4rev1] authenticated\r\n",
                "AUTHENTICATE" => $"{tag} NO [AUTHENTICATIONFAILED] invalid credentials\r\n",
                "LOGOUT" => $"* BYE\r\n{tag} OK bye\r\n",
                _ => $"{tag} OK\r\n",
            } : null;
        });
        var pin = Convert.ToHexString(SHA256.HashData(certificate.RawData));
        return (server, new ServerEndpoint("127.0.0.1", server.Port, TransportSecurity.SslOnConnect, pin), received);
    }

    [Fact]
    public async Task Access_token_is_sent_with_xoauth2()
    {
        var (server, endpoint, received) = Start(acceptToken: true);
        await using (server)
        {
            var result = await Probe().ProbeImapAsync(endpoint, MailCredentials.FromAccessToken("ada@gmail.com", "ya29.token"), Ct);

            Assert.Equal(ProbeOutcome.Success, result.Outcome);
            var authenticate = Assert.Single(received, l => l.Contains("AUTHENTICATE", StringComparison.OrdinalIgnoreCase));
            var payload = authenticate.Split(' ')[^1];
            Assert.Contains("XOAUTH2", authenticate, StringComparison.Ordinal);
            Assert.Equal("user=ada@gmail.com\u0001auth=Bearer ya29.token\u0001\u0001", Encoding.ASCII.GetString(Convert.FromBase64String(payload)));
        }
    }

    [Fact]
    public async Task Refused_token_is_an_authentication_failure()
    {
        var (server, endpoint, _) = Start(acceptToken: false);
        await using (server)
        {
            var result = await Probe().ProbeImapAsync(endpoint, MailCredentials.FromAccessToken("ada@gmail.com", "expired"), Ct);
            Assert.Equal(ProbeOutcome.AuthenticationFailed, result.Outcome);
        }
    }

    [Fact]
    public void Authentication_failures_keep_the_server_reason_for_the_logs()
    {
        var reply = "Invalid credentials (Failure)" + (char)13 + (char)10 + (char)1;
        var detail = MailErrorMapper.Describe(new MailKit.Security.AuthenticationException(reply));
        Assert.Equal("AuthenticationException: Invalid credentials (Failure)", detail);
        Assert.Equal("IOException", MailErrorMapper.Describe(new IOException("socket closed by 10.0.0.1")));
    }

    [Fact]
    public async Task Password_is_never_offered_to_token_mechanisms()
    {
        var (server, endpoint, received) = Start(acceptToken: true);
        await using (server)
        {
            var result = await Probe().ProbeImapAsync(endpoint, new MailCredentials("ada", "pw"), Ct);

            Assert.Equal(ProbeOutcome.Success, result.Outcome);
            var authenticate = Assert.Single(received, l => l.Contains("AUTHENTICATE", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("PLAIN", authenticate, StringComparison.Ordinal);
            Assert.DoesNotContain(received, l => l.Contains("XOAUTH2", StringComparison.Ordinal) || l.Contains("OAUTHBEARER", StringComparison.Ordinal));
        }
    }
}

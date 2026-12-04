// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Mail;

/// <summary><see cref="IMailServerProbe"/> backed by MailKit.</summary>
public sealed partial class MailKitServerProbe : IMailServerProbe
{
    private readonly MailConnectionOptions _options;
    private readonly ILogger<MailKitServerProbe> _logger;

    public MailKitServerProbe(MailConnectionOptions options, ILogger<MailKitServerProbe> logger)
    {
        _options = options;
        _logger = logger;
    }

    public Task<ProbeResult> ProbeImapAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) =>
        ProbeAsync("IMAP", new ImapClient(), endpoint, credentials, cancellationToken);

    public Task<ProbeResult> ProbeSmtpAsync(ServerEndpoint endpoint, MailCredentials credentials, CancellationToken cancellationToken) =>
        ProbeAsync("SMTP", new SmtpClient(), endpoint, credentials, cancellationToken);

    private async Task<ProbeResult> ProbeAsync(
        string protocol,
        MailService client,
        ServerEndpoint endpoint,
        MailCredentials credentials,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(credentials);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.ProbeTimeout);
        var tls = new SecureConnection(endpoint);
        try
        {
            using (client)
            {
                await MailKitConnector.ConnectAndAuthenticateAsync(client, endpoint, credentials, tls, _options.ProbeTimeout, timeout.Token).ConfigureAwait(false);
                await client.DisconnectAsync(quit: true, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (MailErrorMapper.IsExpected(ex))
        {
            var outcome = MailErrorMapper.Classify(ex, tls, timeout.IsCancellationRequested);
            LogFailure(protocol, endpoint.Host, endpoint.Port, outcome, MailErrorMapper.Describe(ex));
            return new ProbeResult(outcome, tls.RejectedCertificate);
        }

        LogSuccess(protocol, endpoint.Host, endpoint.Port);
        return ProbeResult.Success;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Protocol} probe succeeded for {Host}:{Port}")]
    private partial void LogSuccess(string protocol, string host, int port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Protocol} probe failed for {Host}:{Port}: {Outcome} ({Detail})")]
    private partial void LogFailure(string protocol, string host, int port, ProbeOutcome outcome, string detail);
}

internal static class MailKitConnector
{
    public static async Task ConnectAndAuthenticateAsync(
        MailService client,
        ServerEndpoint endpoint,
        MailCredentials credentials,
        SecureConnection tls,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        tls.Apply(client);
        client.Timeout = (int)timeout.TotalMilliseconds;
        await client.ConnectAsync(endpoint.Host, endpoint.Port, SecureConnection.ToSocketOptions(endpoint.Security), cancellationToken).ConfigureAwait(false);
        if (credentials.Kind == CredentialKind.AccessToken)
        {
            await client.AuthenticateAsync(new SaslMechanismOAuth2(credentials.UserName, credentials.Secret), cancellationToken).ConfigureAwait(false);
            return;
        }

        // A password is never offered to token-based mechanisms.
        client.AuthenticationMechanisms.Remove("XOAUTH2");
        client.AuthenticationMechanisms.Remove("OAUTHBEARER");
        await client.AuthenticateAsync(credentials.UserName, credentials.Secret, cancellationToken).ConfigureAwait(false);
    }
}

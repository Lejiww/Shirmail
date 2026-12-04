// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using MimeKit;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Mail;

/// <summary>
/// Sends frozen MIME over SMTP with Shirmail's TLS policy. Failures before the message is handed to
/// the server are safe to retry; a failure while transmitting is reported as uncertain. Once the server
/// accepted the message, the end of the session (QUIT) is best effort: it never changes the outcome.
/// The time allowed grows with the size of the message.
/// </summary>
public sealed partial class MailKitSmtpSender : ISmtpSender
{
    private readonly MailConnectionOptions _options;
    private readonly ILogger<MailKitSmtpSender> _logger;

    public MailKitSmtpSender(MailConnectionOptions options, ILogger<MailKitSmtpSender> logger)
    {
        _options = options;
        _logger = logger;
    }

    public async Task<SendOutcome> SendAsync(Account account, MailCredentials credentials, string envelopeFrom, IReadOnlyList<string> recipients, byte[] mime, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(recipients);
        ArgumentNullException.ThrowIfNull(mime);
        using var client = new SmtpClient();
        var tls = new SecureConnection(account.Outgoing);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.TransferTimeout(mime.LongLength));

        if (!MailboxAddress.TryParse(envelopeFrom, out var sender) || recipients.Count == 0)
        {
            LogInvalidEnvelope(account.Id);
            return new SendOutcome(SendStatus.Rejected);
        }

        var to = new List<MailboxAddress>(recipients.Count);
        foreach (var recipient in recipients)
        {
            if (!MailboxAddress.TryParse(recipient, out var address))
            {
                LogInvalidEnvelope(account.Id);
                return new SendOutcome(SendStatus.Rejected);
            }

            to.Add(address);
        }

        MimeMessage message;
        using (var stream = new MemoryStream(mime, writable: false))
        {
            message = await MimeMessage.LoadAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await MailKitConnector.ConnectAndAuthenticateAsync(client, account.Outgoing, credentials, tls, _options.ProbeTimeout, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (MailErrorMapper.IsExpected(ex))
        {
            var outcome = MailErrorMapper.Classify(ex, tls, timeout.IsCancellationRequested);
            LogNotConnected(account.Id, outcome);
            return new SendOutcome(SendStatus.RetryLater, outcome);
        }

        try
        {
            await client.SendAsync(message, sender, to, timeout.Token).ConfigureAwait(false);
        }
        catch (SmtpCommandException ex)
        {
            // The server answered with an explicit refusal: nothing was delivered.
            var temporary = (int)ex.StatusCode is >= 400 and < 500;
            LogRefused(account.Id, (int)ex.StatusCode);
            return new SendOutcome(temporary ? SendStatus.RetryLater : SendStatus.Rejected, null, $"{(int)ex.StatusCode} {ex.ErrorCode}");
        }
        catch (Exception ex) when (ex is IOException or SmtpProtocolException or OperationCanceledException or TimeoutException)
        {
            // The connection broke after the transaction started: delivery is unknown.
            LogUncertain(account.Id, ex.GetType().Name);
            cancellationToken.ThrowIfCancellationRequested();
            return new SendOutcome(SendStatus.Uncertain, null, ex.GetType().Name);
        }

        await QuitAsync(client, account.Id).ConfigureAwait(false);
        return new SendOutcome(SendStatus.Sent);
    }

    /// <summary>Ends the session politely; the message is already accepted, so a failure here is only logged.</summary>
    private async Task QuitAsync(SmtpClient client, AccountId accountId)
    {
        using var quit = new CancellationTokenSource(QuitTimeout);
        try
        {
            await client.DisconnectAsync(quit: true, quit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (MailErrorMapper.IsExpected(ex))
        {
            var type = ex.GetType().Name;
            LogQuitFailed(accountId, type);
        }
    }

    private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(10);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message for account {AccountId} not sent: an envelope address is not valid")]
    private partial void LogInvalidEnvelope(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "SMTP session for account {AccountId} not closed cleanly after the message was accepted ({ExceptionType})")]
    private partial void LogQuitFailed(AccountId accountId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SMTP connection for account {AccountId} failed: {Outcome}")]
    private partial void LogNotConnected(AccountId accountId, ProbeOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SMTP server refused the message for account {AccountId} (status {Status})")]
    private partial void LogRefused(AccountId accountId, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SMTP transmission interrupted for account {AccountId} ({ExceptionType}): delivery unknown")]
    private partial void LogUncertain(AccountId accountId, string exceptionType);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Compose;

/// <summary>
/// Delivers queued messages over SMTP, one account at a time. Only "connection failed before
/// sending" and temporary refusals are retried automatically; an interrupted transmission becomes
/// <see cref="OutboxState.Uncertain"/> and waits for the user, so a message is never sent twice
/// silently. After a successful send, a copy is appended to the Sent folder and the replied
/// message is flagged as answered (both through the operation queue).
/// </summary>
public sealed partial class OutboxProcessor
{
    public const int MaxAutomaticAttempts = 10;

    private readonly IOutboxStore _outbox;
    private readonly IAccountRepository _accounts;
    private readonly AccountCredentials _credentials;
    private readonly ISmtpSender _smtp;
    private readonly IMailStore _mail;
    private readonly IPendingOperationStore _operations;
    private readonly OperationProcessor _operationProcessor;
    private readonly ILogger<OutboxProcessor> _logger;
    private readonly TimeProvider _time;
    private readonly AccountLocks _locks;

    public OutboxProcessor(
        IOutboxStore outbox,
        IAccountRepository accounts,
        AccountCredentials credentials,
        ISmtpSender smtp,
        IMailStore mail,
        IPendingOperationStore operations,
        OperationProcessor operationProcessor,
        ILogger<OutboxProcessor> logger,
        TimeProvider? time = null,
        AccountLocks? locks = null)
    {
        _time = time ?? TimeProvider.System;
        _locks = locks ?? AccountLocks.Shared;
        _outbox = outbox;
        _accounts = accounts;
        _credentials = credentials;
        _smtp = smtp;
        _mail = mail;
        _operations = operations;
        _operationProcessor = operationProcessor;
        _logger = logger;
    }

    public async Task<OutboxDelivery> SendPendingAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        var gate = _locks.For(accountId, AccountWork.Outbox);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await SendLockedAsync(accountId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<OutboxDelivery> SendLockedAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        var items = await _outbox.ListAsync(accountId, cancellationToken).ConfigureAwait(false);
        // A message whose undo delay is not over yet waits for a later pass.
        var now = _time.GetUtcNow();
        var queued = items.Where(i => i.State == OutboxState.Queued && (i.NotBefore is null || i.NotBefore <= now)).ToList();
        var sent = 0;
        if (queued.Count > 0)
        {
            var account = await _accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false);
            var resolved = account is null ? null : await _credentials.GetAsync(account, cancellationToken).ConfigureAwait(false);
            if (resolved is { Status: not CredentialStatus.Available })
            {
                LogNoCredentials(accountId, resolved.Status);
            }

            if (account is not null && resolved?.Credentials is { } credentials)
            {
                foreach (var item in queued)
                {
                    var outcome = await DeliverAsync(account, credentials, item, cancellationToken).ConfigureAwait(false);
                    if (outcome is null)
                    {
                        continue; // withdrawn (sending undone) or taken by another pass
                    }

                    if (outcome == SendStatus.Sent)
                    {
                        sent++;
                    }
                    else if (outcome == SendStatus.RetryLater)
                    {
                        break; // the server or network is unavailable: keep the rest queued
                    }
                }

                if (sent > 0)
                {
                    await _operationProcessor.FlushAsync(accountId, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        var remaining = await _outbox.ListAsync(accountId, cancellationToken).ConfigureAwait(false);
        return new OutboxDelivery(
            sent,
            remaining.Count(i => i.State == OutboxState.Queued),
            remaining.Count(i => i.State is OutboxState.Failed or OutboxState.Uncertain));
    }

    private async Task<SendStatus?> DeliverAsync(Account account, MailCredentials credentials, OutboxItem item, CancellationToken cancellationToken)
    {
        if (!await _outbox.TryClaimAsync(item.Id, item.Attempts + 1, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        SendOutcome outcome;
        try
        {
            outcome = await _smtp.SendAsync(account, credentials, item.EnvelopeFrom, item.EnvelopeRecipients, item.TransportMime, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled while transmitting: we cannot know whether the server got it.
            await _outbox.SetStateAsync(item.Id, OutboxState.Uncertain, item.Attempts + 1, "Cancelled", CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        // From here the server answered: what it said is recorded even if the caller cancels now,
        // or a message already delivered would stay claimed and could be sent again.
        switch (outcome.Status)
        {
            case SendStatus.Sent:
                // Removed from the outbox first: if what follows fails, the message is never sent twice.
                await _outbox.DeleteAsync(item.Id, CancellationToken.None).ConfigureAwait(false);
                LogSent(account.Id);
                await AfterSentAsync(account, item, CancellationToken.None).ConfigureAwait(false);
                break;
            case SendStatus.RetryLater:
                // A refused OAuth access token is renewed at the next pass instead of failing the message.
                var tokenRefused = account.UsesOAuth && outcome.Connection == ProbeOutcome.AuthenticationFailed;
                if (tokenRefused)
                {
                    _credentials.Invalidate(account.Id);
                }

                var giveUp = item.Attempts + 1 >= MaxAutomaticAttempts
                             || (!tokenRefused && outcome.Connection is ProbeOutcome.AuthenticationFailed)
                             || outcome.Connection is ProbeOutcome.CertificateRejected or ProbeOutcome.TlsUnavailable;
                await _outbox.SetStateAsync(item.Id, giveUp ? OutboxState.Failed : OutboxState.Queued, item.Attempts + 1, Describe(outcome), CancellationToken.None).ConfigureAwait(false);
                LogRetry(account.Id, outcome.Connection, giveUp);
                return SendStatus.RetryLater;
            case SendStatus.Rejected:
                await _outbox.SetStateAsync(item.Id, OutboxState.Failed, item.Attempts + 1, Describe(outcome), CancellationToken.None).ConfigureAwait(false);
                LogRejected(account.Id);
                break;
            case SendStatus.Uncertain:
                await _outbox.SetStateAsync(item.Id, OutboxState.Uncertain, item.Attempts + 1, Describe(outcome), CancellationToken.None).ConfigureAwait(false);
                LogUncertain(account.Id);
                break;
        }

        return outcome.Status;
    }

    private async Task AfterSentAsync(Account account, OutboxItem item, CancellationToken cancellationToken)
    {
        // Separate copies of one message (Bcc recipients of an encrypted message): only the first one is archived.
        if (item.ArchiveMime.Length > 0 && account.SaveSentCopy && await _mail.GetFolderByRoleAsync(account.Id, SpecialFolder.Sent, cancellationToken).ConfigureAwait(false) is { } sent)
        {
            await _operations.EnqueueAsync(
                new PendingOperation(0, account.Id, OperationKind.Append, sent.Path, 0, [], MessageMarks.Seen, MessageMarks.None, null, item.ArchiveMime, 0),
                cancellationToken).ConfigureAwait(false);
        }

        var replied = item.RepliedMessage is { } key ? await _mail.GetMessagesAsync([key], cancellationToken).ConfigureAwait(false) : [];
        if (replied.Count > 0 && replied[0] is var original && await _mail.GetFolderAsync(original.FolderId, cancellationToken).ConfigureAwait(false) is { } folder)
        {
            await _mail.SetFlagsLocallyAsync([original.Key], MessageMarks.Answered, MessageMarks.None, cancellationToken).ConfigureAwait(false);
            await _operations.EnqueueAsync(
                new PendingOperation(0, account.Id, OperationKind.SetFlags, folder.Path, original.UidValidity, [original.Uid], MessageMarks.Answered, MessageMarks.None, null, null, 0),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static string Describe(SendOutcome outcome) =>
        outcome.Connection is { } connection ? connection.ToString() : outcome.ServerReply ?? outcome.Status.ToString();

    [LoggerMessage(Level = LogLevel.Information, Message = "Message sent for account {AccountId}")]
    private partial void LogSent(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending postponed for account {AccountId}: {Connection} (given up: {GiveUp})")]
    private partial void LogRetry(AccountId accountId, ProbeOutcome? connection, bool giveUp);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message rejected by the SMTP server for account {AccountId}")]
    private partial void LogRejected(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery status unknown for account {AccountId}: the connection broke during transmission")]
    private partial void LogUncertain(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox of account {AccountId} not sent: credentials {Status}")]
    private partial void LogNoCredentials(AccountId accountId, CredentialStatus status);
}

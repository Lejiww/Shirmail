// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Compose;

public enum SendValidation
{
    Valid,
    NoRecipient,
    InvalidRecipient,
    AttachmentsTooLarge,
    AccountNotFound,
}

public sealed record SendRequestResult(SendValidation Validation, IReadOnlyList<string> InvalidRecipients, OutboxItem? Item, OutboxDelivery? Delivery)
{
    public bool Accepted => Validation == SendValidation.Valid;
}

public sealed record OutboxDelivery(int Sent, int Waiting, int NeedsAttention);

/// <summary>
/// Use case: validate a draft, freeze it as MIME in the outbox (removing the draft), then try to
/// deliver the outbox. Nothing is ever reported as sent before the SMTP server accepted it.
/// </summary>
public sealed partial class SendMessage
{
    private readonly IDraftStore _drafts;
    private readonly IOutboxStore _outbox;
    private readonly IAccountRepository _accounts;
    private readonly IMimeComposer _mime;
    private readonly OutboxProcessor _processor;
    private readonly TimeProvider _time;
    private readonly ILogger<SendMessage> _logger;

    public SendMessage(IDraftStore drafts, IOutboxStore outbox, IAccountRepository accounts, IMimeComposer mime, OutboxProcessor processor, TimeProvider time, ILogger<SendMessage> logger)
    {
        _drafts = drafts;
        _outbox = outbox;
        _accounts = accounts;
        _mime = mime;
        _processor = processor;
        _time = time;
        _logger = logger;
    }

    public static (SendValidation Validation, IReadOnlyList<string> Invalid, RecipientParseResult To, RecipientParseResult Cc, RecipientParseResult Bcc) Validate(Draft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var to = ComposeRules.ParseRecipients(draft.To);
        var cc = ComposeRules.ParseRecipients(draft.Cc);
        var bcc = ComposeRules.ParseRecipients(draft.Bcc);
        var invalid = to.Invalid.Concat(cc.Invalid).Concat(bcc.Invalid).ToList();
        if (invalid.Count > 0)
        {
            return (SendValidation.InvalidRecipient, invalid, to, cc, bcc);
        }

        if (to.Addresses.Count + cc.Addresses.Count + bcc.Addresses.Count == 0)
        {
            return (SendValidation.NoRecipient, [], to, cc, bcc);
        }

        return draft.Attachments.Sum(a => a.Size) > ComposeRules.MaxAttachmentBytes
            ? (SendValidation.AttachmentsTooLarge, [], to, cc, bcc)
            : (SendValidation.Valid, [], to, cc, bcc);
    }

    /// <summary>
    /// Freezes the draft in the outbox and sends it. With <paramref name="undoDelay"/>, the message waits that long in
    /// the outbox (even if Shirmail is closed meanwhile, it leaves at the next start) and can be withdrawn
    /// with <see cref="UndoAsync"/>; <see cref="OutboxProcessor.SendPendingAsync"/> sends it once the delay is over.
    /// </summary>
    public async Task<SendRequestResult> ExecuteAsync(Draft draft, CancellationToken cancellationToken, TimeSpan undoDelay = default)
    {
        var queued = await QueueAsync(draft, undoDelay, cancellationToken).ConfigureAwait(false);
        if (!queued.Accepted || undoDelay > TimeSpan.Zero)
        {
            return queued;
        }

        var delivery = await _processor.SendPendingAsync(draft.AccountId, cancellationToken).ConfigureAwait(false);
        return queued with { Delivery = delivery };
    }

    /// <summary>Validates the draft and freezes it in the outbox (removing the draft), without sending it.</summary>
    private async Task<SendRequestResult> QueueAsync(Draft draft, TimeSpan undoDelay, CancellationToken cancellationToken)
    {
        var (validation, invalid, to, cc, bcc) = Validate(draft);
        if (validation != SendValidation.Valid)
        {
            return new SendRequestResult(validation, invalid, null, null);
        }

        var account = await _accounts.GetAsync(draft.AccountId, cancellationToken).ConfigureAwait(false);
        if (account is null)
        {
            return new SendRequestResult(SendValidation.AccountNotFound, [], null, null);
        }

        var message = new OutgoingMessage(
            new MailboxAddress(string.IsNullOrWhiteSpace(account.DisplayName) ? null : account.DisplayName, account.EmailAddress),
            to.Addresses,
            cc.Addresses,
            bcc.Addresses,
            draft.Subject.Trim(),
            draft.Body,
            [.. draft.Attachments.Select(a => new OutgoingAttachment(a.FileName, a.ContentType, a.Content))],
            draft.MessageId,
            draft.InReplyTo,
            draft.References,
            _time.GetUtcNow())
        {
            HtmlBody = string.IsNullOrWhiteSpace(draft.HtmlBody) ? null : draft.HtmlBody,
            Calendar = draft.Calendar,
        };
        var (transport, archive) = _mime.Compose(message);

        var item = await _outbox.AddAsync(
            new OutboxItem(
                0,
                account.Id,
                message.MessageId,
                message.Subject,
                ComposeRules.FormatRecipients(message.To.Concat(message.Cc)),
                account.EmailAddress,
                [.. message.AllRecipients.Select(a => a.Address)],
                transport,
                archive,
                draft.RepliedMessage,
                OutboxState.Queued,
                0,
                null,
                _time.GetUtcNow())
            {
                NotBefore = undoDelay > TimeSpan.Zero ? _time.GetUtcNow() + undoDelay : null,
            },
            cancellationToken).ConfigureAwait(false);

        if (!draft.IsNew)
        {
            await _drafts.DeleteAsync(draft.Id, cancellationToken).ConfigureAwait(false);
        }

        LogQueued(account.Id, message.AllRecipients.Count);
        return new SendRequestResult(SendValidation.Valid, [], item, null);
    }

    /// <summary>
    /// "Send later": sends the drafts of an account whose scheduled time has come, except the ones open in an
    /// editor right now (<paramref name="skip"/>; they leave once closed). A draft that can no longer be sent
    /// (recipient removed, account gone) stays a draft, unscheduled, for the user to look at. The drafts are all
    /// queued first, then the outbox is delivered once. Returns how many left.
    /// </summary>
    public async Task<int> SendDueScheduledAsync(AccountId accountId, IReadOnlySet<DraftId> skip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(skip);
        var now = _time.GetUtcNow();
        var due = (await _drafts.ListDueAsync(accountId, now, cancellationToken).ConfigureAwait(false))
            .Where(d => !skip.Contains(d.Id))
            .ToList();
        var sent = 0;
        foreach (var draft in due)
        {
            var result = await QueueAsync(draft with { ScheduledAt = null }, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
            if (result.Accepted)
            {
                sent++;
                LogScheduledSent(accountId);
            }
            else
            {
                await _drafts.SaveAsync(draft with { ScheduledAt = null, UpdatedAt = now }, cancellationToken).ConfigureAwait(false);
                LogScheduledRefused(accountId, result.Validation);
            }
        }

        if (sent > 0)
        {
            await _processor.SendPendingAsync(accountId, cancellationToken).ConfigureAwait(false);
        }

        return sent;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Scheduled message of account {AccountId} handed to the outbox")]
    private partial void LogScheduledSent(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduled message of account {AccountId} could not leave ({Validation}): kept as a draft")]
    private partial void LogScheduledRefused(AccountId accountId, SendValidation validation);

    /// <summary>
    /// Takes back a message whose sending is still waiting and makes it a draft again. Null when it is too late
    /// (already being sent, or sent).
    /// </summary>
    public async Task<Draft?> UndoAsync(OutboxItem item, Draft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(draft);
        if (!await _outbox.TryWithdrawAsync(item.Id, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        LogSendUndone(item.AccountId);
        return await _drafts.SaveAsync(draft with { Id = new DraftId(0), UpdatedAt = _time.GetUtcNow() }, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending undone for account {AccountId}: the message is a draft again")]
    private partial void LogSendUndone(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Message queued for account {AccountId} ({RecipientCount} recipients)")]
    private partial void LogQueued(AccountId accountId, int recipientCount);
}

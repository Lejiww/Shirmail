// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Mail;
using Shirmail.Application.Smime;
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

    /// <summary>Signing or encryption is asked and cannot be done now (see <see cref="SendRequestResult.SmimeIssues"/>): nothing leaves.</summary>
    SmimeNotReady,

    /// <summary>The message quotes an encrypted message and would leave unencrypted: the user has to choose explicitly.</summary>
    UnprotectedQuote,
}

public sealed record SendRequestResult(SendValidation Validation, IReadOnlyList<string> InvalidRecipients, OutboxItem? Item, OutboxDelivery? Delivery)
{
    public bool Accepted => Validation == SendValidation.Valid;

    /// <summary>Why the message could not be signed or encrypted, recipient by recipient.</summary>
    public IReadOnlyList<SmimeIssue> SmimeIssues { get; init; } = [];

    /// <summary>
    /// Every copy queued: one, or with encryption and Bcc recipients, one per Bcc recipient besides the main one, so that
    /// no copy reveals who else received it (RFC 9787, 9.4). Only <see cref="Item"/> is archived in Sent.
    /// </summary>
    public IReadOnlyList<OutboxItem> Items { get; init; } = [];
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
    private readonly ISmimeProtector? _smime;
    private readonly ISmimeKeyStore? _smimeKeys;
    private readonly AccountLocks _locks;

    public SendMessage(
        IDraftStore drafts,
        IOutboxStore outbox,
        IAccountRepository accounts,
        IMimeComposer mime,
        OutboxProcessor processor,
        TimeProvider time,
        ILogger<SendMessage> logger,
        ISmimeProtector? smime = null,
        ISmimeKeyStore? smimeKeys = null,
        AccountLocks? locks = null)
    {
        _smime = smime;
        _smimeKeys = smimeKeys;
        _locks = locks ?? AccountLocks.Shared;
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

        var (sign, encrypt) = await SmimeChoiceAsync(draft, account.Id, cancellationToken).ConfigureAwait(false);
        if (!encrypt && draft.QuotesEncrypted && !draft.UnprotectedQuoteConfirmed)
        {
            return new SendRequestResult(SendValidation.UnprotectedQuote, [], null, null);
        }

        var everyone = to.Addresses.Concat(cc.Addresses).Concat(bcc.Addresses).Select(a => a.Address).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (sign || encrypt)
        {
            var issues = _smime is null
                ? [new SmimeIssue(sign ? SmimeProblem.NoSigningIdentity : SmimeProblem.NoOwnEncryptionCertificate, account.EmailAddress)]
                : await _smime.CheckAsync(account.Id, account.EmailAddress, sign, encrypt, everyone, cancellationToken).ConfigureAwait(false);
            if (issues.Count > 0)
            {
                LogSmimeRefused(account.Id, issues.Count);
                return new SendRequestResult(SendValidation.SmimeNotReady, [], null, null) { SmimeIssues = issues };
            }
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

        List<(byte[] Mime, IReadOnlyList<MailboxAddress> Envelope)> copies;
        try
        {
            (copies, archive) = await ProtectCopiesAsync(account, message, transport, archive, sign, encrypt, cancellationToken).ConfigureAwait(false);
        }
        catch (SmimeProtectionException ex)
        {
            // Never sent in clear after a failure: the draft stays as it is.
            LogSmimeRefused(account.Id, ex.Issues.Count);
            return new SendRequestResult(SendValidation.SmimeNotReady, [], null, null) { SmimeIssues = ex.Issues };
        }

        var items = new List<OutboxItem>();
        var notBefore = undoDelay > TimeSpan.Zero ? _time.GetUtcNow() + undoDelay : (DateTimeOffset?)null;
        for (var i = 0; i < copies.Count; i++)
        {
            var (mime, envelope) = copies[i];
            items.Add(await _outbox.AddAsync(
                new OutboxItem(
                    0,
                    account.Id,
                    CopyKey(message.MessageId, i),
                    message.Subject,
                    ComposeRules.FormatRecipients(i == 0 && copies.Count == 1 ? message.To.Concat(message.Cc) : envelope),
                    account.EmailAddress,
                    [.. envelope.Select(a => a.Address)],
                    mime,
                    i == 0 ? archive : [],
                    i == 0 ? draft.RepliedMessage : null,
                    OutboxState.Queued,
                    0,
                    null,
                    _time.GetUtcNow())
                {
                    NotBefore = notBefore,
                },
                cancellationToken).ConfigureAwait(false));
        }

        var item = items[0];

        if (!draft.IsNew)
        {
            await _drafts.DeleteAsync(draft.Id, cancellationToken).ConfigureAwait(false);
        }

        LogQueued(account.Id, message.AllRecipients.Count);
        return new SendRequestResult(SendValidation.Valid, [], item, null) { Items = items };
    }

    /// <summary>The draft's own choice, else the account's defaults (rules and assistants follow them too).</summary>
    private async Task<(bool Sign, bool Encrypt)> SmimeChoiceAsync(Draft draft, Domain.Accounts.AccountId accountId, CancellationToken cancellationToken)
    {
        if (draft.Smime is { } choice)
        {
            return (choice.Sign, choice.Encrypt);
        }

        var defaults = _smimeKeys is null ? SmimeDefaults.Off : await _smimeKeys.GetDefaultsAsync(accountId, cancellationToken).ConfigureAwait(false);
        return (defaults.Sign, defaults.Encrypt);
    }

    /// <summary>
    /// The copies to hand to SMTP and the one to archive. Signed only: one copy (a signature reveals no recipient).
    /// Encrypted: the copy for To and Cc is encrypted for them and the sender; each Bcc recipient gets a copy encrypted
    /// for them and the sender only; the archived copy (with its Bcc header) is encrypted for the sender only.
    /// </summary>
    private async Task<(List<(byte[] Mime, IReadOnlyList<MailboxAddress> Envelope)> Copies, byte[] Archive)> ProtectCopiesAsync(
        Account account, OutgoingMessage message, byte[] transport, byte[] archive, bool sign, bool encrypt, CancellationToken cancellationToken)
    {
        var all = message.AllRecipients.ToList();
        if (!sign && !encrypt)
        {
            return ([(transport, all)], archive);
        }

        var smime = _smime ?? throw new SmimeProtectionException("S/MIME is not available");
        var from = account.EmailAddress;
        if (!encrypt)
        {
            var signed = await smime.ProtectAsync(account.Id, from, transport, true, null, cancellationToken).ConfigureAwait(false);
            var signedArchive = message.Bcc.Count == 0 ? signed : await smime.ProtectAsync(account.Id, from, archive, true, null, cancellationToken).ConfigureAwait(false);
            return ([(signed, all)], signedArchive);
        }

        var copies = new List<(byte[] Mime, IReadOnlyList<MailboxAddress> Envelope)>();
        var visible = message.To.Concat(message.Cc).ToList();
        if (message.Bcc.Count == 0)
        {
            var only = await smime.ProtectAsync(account.Id, from, transport, sign, [.. visible.Select(a => a.Address)], cancellationToken).ConfigureAwait(false);
            return ([(only, visible)], only);
        }

        if (visible.Count > 0)
        {
            copies.Add((await smime.ProtectAsync(account.Id, from, transport, sign, [.. visible.Select(a => a.Address)], cancellationToken).ConfigureAwait(false), visible));
        }

        foreach (var hidden in message.Bcc.DistinctBy(a => a.Address, StringComparer.OrdinalIgnoreCase))
        {
            copies.Add((await smime.ProtectAsync(account.Id, from, transport, sign, [hidden.Address], cancellationToken).ConfigureAwait(false), [hidden]));
        }

        return (copies, await smime.ProtectAsync(account.Id, from, archive, sign, [], cancellationToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message of account {AccountId} not queued: {IssueCount} S/MIME problem(s)")]
    private partial void LogSmimeRefused(Domain.Accounts.AccountId accountId, int issueCount);

    /// <summary>When the next message to send later leaves, of any account (null: none).</summary>
    public Task<DateTimeOffset?> NextScheduledAsync(CancellationToken cancellationToken) => _drafts.GetNextScheduledAsync(cancellationToken);

    /// <summary>
    /// "Send later": sends the drafts of an account whose scheduled time has come, except the ones open in an
    /// editor right now (<paramref name="skip"/>; they leave once closed). A draft that can no longer be sent
    /// (recipient removed, account gone) stays a draft, unscheduled, for the user to look at. The drafts are all
    /// queued first, then the outbox is delivered once. Returns how many left; the drafts kept back (signing or
    /// encryption no longer possible, for instance) are added to <paramref name="refused"/>, for the user to be told.
    /// </summary>
    public async Task<int> SendDueScheduledAsync(AccountId accountId, IReadOnlySet<DraftId> skip, CancellationToken cancellationToken, ICollection<DraftId>? refused = null)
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
                refused?.Add(draft.Id);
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

        // Every copy of the message (one per Bcc recipient when encrypted) is taken back, or none: the outbox is not
        // being delivered meanwhile.
        var gate = _locks.For(item.AccountId, AccountWork.Outbox);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var copies = (await _outbox.ListAsync(item.AccountId, cancellationToken).ConfigureAwait(false))
                .Where(i => i.Id == item.Id || (IsCopyOf(i.MessageId, item.MessageId) && i.State == OutboxState.Queued && i.NotBefore == item.NotBefore))
                .ToList();
            if (copies.All(c => c.Id != item.Id) || copies.Any(c => c.State != OutboxState.Queued))
            {
                return null;
            }

            foreach (var copy in copies)
            {
                await _outbox.TryWithdrawAsync(copy.Id, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }

        LogSendUndone(item.AccountId);
        return await _drafts.SaveAsync(draft with { Id = new DraftId(0), UpdatedAt = _time.GetUtcNow() }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The key of a copy in the outbox, unique there (a message is queued once even when asked twice): the message's own
    /// Message-ID for the first copy, with the copy's rank after it for the others (one per Bcc recipient when encrypted).
    /// The Message-ID header of every copy stays the same.
    /// </summary>
    internal static string CopyKey(string messageId, int copy) => copy == 0 ? messageId : $"{messageId}#{copy}";

    private static bool IsCopyOf(string key, string firstKey) =>
        key == firstKey || key.StartsWith(firstKey + "#", StringComparison.Ordinal);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending undone for account {AccountId}: the message is a draft again")]
    private partial void LogSendUndone(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Message queued for account {AccountId} ({RecipientCount} recipients)")]
    private partial void LogQueued(AccountId accountId, int recipientCount);
}

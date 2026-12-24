// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Compose;

public readonly record struct DraftId(long Value);

public sealed record DraftAttachment(string FileName, string ContentType, byte[] Content)
{
    public long Size => Content.LongLength;
}

/// <summary>A message being written. Kept locally until it is sent or discarded.</summary>
public sealed record Draft(
    DraftId Id,
    AccountId AccountId,
    string To,
    string Cc,
    string Bcc,
    string Subject,
    string Body,
    IReadOnlyList<DraftAttachment> Attachments,
    string MessageId,
    string? InReplyTo,
    IReadOnlyList<string> References,
    MessageKey? RepliedMessage,
    DateTimeOffset UpdatedAt)
{
    public bool IsNew => Id.Value == 0;

    /// <summary>Formatted body from the HTML editor, or null when the message is plain text (<see cref="Body"/> is then the only body).</summary>
    public string? HtmlBody { get; init; }

    /// <summary>A calendar invitation or answer sent with the message (never kept as a draft), or null.</summary>
    public CalendarPart? Calendar { get; init; }

    /// <summary>"Send later": the draft leaves on its own at this time (null: not scheduled).</summary>
    public DateTimeOffset? ScheduledAt { get; init; }

    /// <summary>S/MIME signing and encryption chosen for this message; null: the account's defaults apply.</summary>
    public SmimeChoice? Smime { get; init; }

    /// <summary>Answers or forwards a message that was encrypted: sending it unencrypted needs an explicit choice.</summary>
    public bool QuotesEncrypted { get; init; }

    /// <summary>The user confirmed, for this sending only, that the quoted encrypted text may leave unencrypted (never saved).</summary>
    public bool UnprotectedQuoteConfirmed { get; init; }

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(To) && string.IsNullOrWhiteSpace(Cc) && string.IsNullOrWhiteSpace(Bcc)
        && string.IsNullOrWhiteSpace(Subject) && string.IsNullOrWhiteSpace(Body) && Attachments.Count == 0;
}

/// <summary>Sign and encrypt one message with S/MIME (both independent).</summary>
public sealed record SmimeChoice(bool Sign, bool Encrypt);

public interface IDraftStore
{
    /// <summary>Inserts or updates; returns the draft with its identifier.</summary>
    Task<Draft> SaveAsync(Draft draft, CancellationToken cancellationToken);

    Task<Draft?> GetAsync(DraftId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Draft>> ListAsync(AccountId accountId, CancellationToken cancellationToken);

    /// <summary>The scheduled drafts of an account whose time has come (at or before <paramref name="now"/>), earliest first.</summary>
    Task<IReadOnlyList<Draft>> ListDueAsync(AccountId accountId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>When the next scheduled draft leaves, of any account (null: none is scheduled).</summary>
    Task<DateTimeOffset?> GetNextScheduledAsync(CancellationToken cancellationToken);

    Task DeleteAsync(DraftId id, CancellationToken cancellationToken);
}

public enum OutboxState
{
    Queued,
    Sending,
    Failed,
    Uncertain,
}

/// <summary>
/// A message handed to the outbox. Its MIME is frozen (same Message-ID on every attempt) so that a
/// retry never produces a different message.
/// </summary>
public sealed record OutboxItem(
    long Id,
    AccountId AccountId,
    string MessageId,
    string Subject,
    string RecipientsText,
    string EnvelopeFrom,
    IReadOnlyList<string> EnvelopeRecipients,
    byte[] TransportMime,
    byte[] ArchiveMime,
    MessageKey? RepliedMessage,
    OutboxState State,
    int Attempts,
    string? LastError,
    DateTimeOffset CreatedAt)
{
    /// <summary>Not sent before this time: the user can still undo the sending (null: as soon as possible).</summary>
    public DateTimeOffset? NotBefore { get; init; }
}

public interface IOutboxStore
{
    Task<OutboxItem> AddAsync(OutboxItem item, CancellationToken cancellationToken);

    Task<IReadOnlyList<OutboxItem>> ListAsync(AccountId accountId, CancellationToken cancellationToken);

    Task<OutboxItem?> GetAsync(long id, CancellationToken cancellationToken);

    Task SetStateAsync(long id, OutboxState state, int attempts, string? lastError, CancellationToken cancellationToken);

    /// <summary>
    /// Marks a queued item <see cref="OutboxState.Sending"/>, only if it is still queued (it may have been
    /// withdrawn meanwhile). True when this caller may send it.
    /// </summary>
    Task<bool> TryClaimAsync(long id, int attempts, CancellationToken cancellationToken);

    /// <summary>Removes a queued item, only if it was not claimed for sending. True when withdrawn.</summary>
    Task<bool> TryWithdrawAsync(long id, CancellationToken cancellationToken);

    /// <summary>
    /// Puts a <see cref="OutboxState.Failed"/> or <see cref="OutboxState.Uncertain"/> item back in the
    /// queue (attempts and error cleared) in one step, only if it is still in one of these states.
    /// True when requeued; false when it is gone, queued or being sent.
    /// </summary>
    Task<bool> TryRequeueAsync(long id, CancellationToken cancellationToken);

    Task DeleteAsync(long id, CancellationToken cancellationToken);

    /// <summary>Items left in <see cref="OutboxState.Sending"/> by a crash become <see cref="OutboxState.Uncertain"/>.</summary>
    Task<int> RecoverInterruptedAsync(CancellationToken cancellationToken);
}

/// <summary>Builds the MIME of an outgoing message: one copy for transport (no Bcc header) and one to archive.</summary>
public interface IMimeComposer
{
    (byte[] Transport, byte[] Archive) Compose(OutgoingMessage message);
}

public enum SendStatus
{
    Sent,

    /// <summary>The server refused the message permanently (5xx): it will not be retried automatically.</summary>
    Rejected,

    /// <summary>Temporary refusal (4xx) or connection failure before any data was sent: safe to retry.</summary>
    RetryLater,

    /// <summary>The connection broke while the message was being transmitted: it may or may not have been delivered.</summary>
    Uncertain,
}

public sealed record SendOutcome(SendStatus Status, ProbeOutcome? Connection = null, string? ServerReply = null);

public interface ISmtpSender
{
    Task<SendOutcome> SendAsync(Account account, MailCredentials credentials, string envelopeFrom, IReadOnlyList<string> recipients, byte[] mime, CancellationToken cancellationToken);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Application.Compose;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>The lines that introduce a quoted or forwarded message, in the user's language (given by the presentation).</summary>
public interface IQuoteTexts
{
    QuoteTexts Quote(MessageSummary original);
}

/// <summary>What became of a message a rule wanted to send.</summary>
public enum RuleMailOutcome
{
    /// <summary>Handed to the outbox: it leaves like any message, and lands in Sent.</summary>
    Sent,

    /// <summary>Not sent, on purpose: an automatic message, the account's own address, already answered lately, or too many in the hour.</summary>
    Skipped,

    /// <summary>Not sent: an invalid address, a template gone, or the message could not be prepared.</summary>
    Failed,
}

/// <summary>
/// Mail sent by rules: forwards and answers with a template. Sending without the user is what mail loops and
/// spam are made of, so each one goes through safeguards: nothing is sent to the account itself, nothing answers
/// an automatic message (Auto-Submitted, Precedence bulk or list, mailing lists, no-reply and mailer-daemon
/// senders), a sender gets one automatic answer every <see cref="ReplyEvery"/> at most, and an account sends
/// <see cref="MaxPerHour"/> such messages an hour at most. What is sent goes through the outbox, so it shows in
/// Sent like the user's own messages.
/// </summary>
public sealed partial class RuleMail
{
    public const int MaxPerHour = 20;
    public static readonly TimeSpan ReplyEvery = TimeSpan.FromDays(4);

    private static readonly string[] AutomaticSenders = ["noreply", "no-reply", "donotreply", "do-not-reply", "mailer-daemon", "postmaster", "bounce"];

    private readonly Composer _composer;
    private readonly SendMessage _send;
    private readonly IAccountRepository _accounts;
    private readonly MessageTemplates _templates;
    private readonly IQuoteTexts _texts;
    private readonly MailQueries? _queries;
    private readonly TimeProvider _time;
    private readonly ILogger<RuleMail> _logger;
    private readonly ConcurrentDictionary<AccountId, ConcurrentQueue<DateTimeOffset>> _sent = new();
    private readonly ConcurrentDictionary<(AccountId, string), DateTimeOffset> _answered = new();

    public RuleMail(Composer composer, SendMessage send, IAccountRepository accounts, MessageTemplates templates, IQuoteTexts texts, TimeProvider time, ILogger<RuleMail> logger, MailQueries? queries = null)
    {
        _composer = composer;
        _send = send;
        _accounts = accounts;
        _templates = templates;
        _texts = texts;
        _queries = queries;
        _time = time;
        _logger = logger;
    }

    /// <summary>The message was written by a machine, or is part of a list: never answer it automatically.</summary>
    public static bool IsAutomatic(MessageSummary message, IReadOnlyList<HeaderField>? headers)
    {
        ArgumentNullException.ThrowIfNull(message);
        var from = message.From?.Address ?? string.Empty;
        var local = from.Contains('@', StringComparison.Ordinal) ? from[..from.IndexOf('@', StringComparison.Ordinal)] : from;
        if (from.Length == 0 || AutomaticSenders.Any(a => local.Contains(a, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        foreach (var header in headers ?? [])
        {
            var value = header.Value.Trim();
            if ((header.Name.Equals("Auto-Submitted", StringComparison.OrdinalIgnoreCase) && !value.Equals("no", StringComparison.OrdinalIgnoreCase))
                || (header.Name.Equals("Precedence", StringComparison.OrdinalIgnoreCase) && value.ToLowerInvariant() is "bulk" or "list" or "junk")
                || header.Name.Equals("List-Id", StringComparison.OrdinalIgnoreCase)
                || header.Name.Equals("List-Unsubscribe", StringComparison.OrdinalIgnoreCase)
                || header.Name.Equals("X-Autoreply", StringComparison.OrdinalIgnoreCase)
                || header.Name.Equals("X-Autorespond", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Forwards <paramref name="original"/> (with its attachments) to <paramref name="to"/>.</summary>
    public async Task<RuleMailOutcome> ForwardAsync(AccountId accountId, MessageSummary original, string to, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (await _accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false) is not { } account
            || !ComposeRules.TryParseRecipient(to, out var recipient))
        {
            return RuleMailOutcome.Failed;
        }

        if (IsOwn(account, recipient.Address) || IsOwn(account, original.From?.Address) || !TakeSlot(accountId))
        {
            return RuleMailOutcome.Skipped;
        }

        var content = _queries is { } queries ? (await queries.GetContentAsync(accountId, original.Key, cancellationToken).ConfigureAwait(false)).Content : null;
        var forward = await _composer.PrepareForwardAsync(account, original, content, _texts.Quote(original), cancellationToken).ConfigureAwait(false);
        return await SendAsync(forward.Draft with { To = ComposeRules.FormatRecipient(recipient) }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Answers the sender of <paramref name="original"/> with a template (once every <see cref="ReplyEvery"/> per sender).</summary>
    public async Task<RuleMailOutcome> ReplyAsync(AccountId accountId, MessageSummary original, TemplateId templateId, IReadOnlyList<HeaderField>? headers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (await _accounts.GetAsync(accountId, cancellationToken).ConfigureAwait(false) is not { } account
            || (await _templates.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(t => t.Id == templateId) is not { } template)
        {
            return RuleMailOutcome.Failed;
        }

        var sender = original.From?.Address ?? string.Empty;
        var now = _time.GetUtcNow();
        var key = (accountId, sender.ToLowerInvariant());
        if (IsAutomatic(original, headers) || IsOwn(account, sender)
            || (_answered.TryGetValue(key, out var last) && now - last < ReplyEvery)
            || !TakeSlot(accountId))
        {
            return RuleMailOutcome.Skipped;
        }

        var draft = _composer.CreateNew(account) with
        {
            To = ComposeRules.FormatRecipient(original.From!),
            Subject = string.IsNullOrWhiteSpace(template.Subject) ? ComposeRules.ReplySubject(original.Subject) : template.Subject,
            Body = template.Body,
            HtmlBody = template.HtmlBody,
            InReplyTo = original.MessageIdHeader,
            References = original.MessageIdHeader is { } id ? [id] : [],
            RepliedMessage = original.Key,
        };
        var outcome = await SendAsync(draft, cancellationToken).ConfigureAwait(false);
        if (outcome == RuleMailOutcome.Sent)
        {
            _answered[key] = now;
        }

        return outcome;
    }

    private async Task<RuleMailOutcome> SendAsync(Draft draft, CancellationToken cancellationToken)
    {
        var saved = await _composer.SaveAsync(draft, cancellationToken).ConfigureAwait(false);
        var result = await _send.ExecuteAsync(saved, cancellationToken).ConfigureAwait(false);
        if (result.Validation != SendValidation.Valid)
        {
            LogNotSent(result.Validation);
            await _composer.DiscardAsync(saved.Id, cancellationToken).ConfigureAwait(false);
            return RuleMailOutcome.Failed;
        }

        return RuleMailOutcome.Sent;
    }

    /// <summary>One more message in the hour for the account, unless <see cref="MaxPerHour"/> are reached.</summary>
    private bool TakeSlot(AccountId accountId)
    {
        var now = _time.GetUtcNow();
        var queue = _sent.GetOrAdd(accountId, _ => new ConcurrentQueue<DateTimeOffset>());
        lock (queue)
        {
            while (queue.TryPeek(out var oldest) && now - oldest > TimeSpan.FromHours(1))
            {
                queue.TryDequeue(out _);
            }

            if (queue.Count >= MaxPerHour)
            {
                LogLimit(accountId);
                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }

    private static bool IsOwn(Account account, string? address) =>
        !string.IsNullOrWhiteSpace(address) && address.Trim().Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A message prepared by a rule was not sent ({Validation})")]
    private partial void LogNotSent(SendValidation validation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rules of account {AccountId} reached their limit of messages sent in an hour")]
    private partial void LogLimit(AccountId accountId);
}

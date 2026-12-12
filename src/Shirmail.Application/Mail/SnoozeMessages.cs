// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>
/// Snooze: a message leaves its list until a chosen time, then comes back unread (marked on the server too, so it
/// stands out). Kept on this computer: IMAP has no standard snooze, and the server keeps the message where it is.
/// </summary>
public sealed partial class SnoozeMessages
{
    private readonly IMailStore _store;
    private readonly MessageActions _actions;
    private readonly TimeProvider _time;
    private readonly ILogger<SnoozeMessages> _logger;

    public SnoozeMessages(IMailStore store, MessageActions actions, TimeProvider time, ILogger<SnoozeMessages> logger)
    {
        _store = store;
        _actions = actions;
        _time = time;
        _logger = logger;
    }

    public Task SnoozeAsync(IReadOnlyList<MessageKey> keys, DateTimeOffset until, CancellationToken cancellationToken) =>
        _store.SnoozeAsync(keys, until, false, cancellationToken);

    /// <summary>Snoozes messages that come back only if nobody else wrote in their conversation by then.</summary>
    public Task SnoozeUnlessRepliedAsync(IReadOnlyList<MessageKey> keys, DateTimeOffset until, CancellationToken cancellationToken) =>
        _store.SnoozeAsync(keys, until, true, cancellationToken);

    /// <summary>The snoozed messages of an account that come back only if nobody replied.</summary>
    public Task<IReadOnlySet<MessageKey>> ListUnlessRepliedAsync(AccountId accountId, CancellationToken cancellationToken) =>
        _store.GetSnoozesUnlessRepliedAsync(accountId, cancellationToken);

    public Task<IReadOnlyList<(MessageSummary Message, DateTimeOffset Until)>> ListAsync(AccountId accountId, CancellationToken cancellationToken) =>
        _store.GetSnoozedAsync(accountId, cancellationToken);

    /// <summary>Brings messages back now, unread. Returns how many came back.</summary>
    public async Task<int> BringBackAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken)
    {
        var back = await _store.UnsnoozeAsync(keys, cancellationToken).ConfigureAwait(false);
        if (back.Count > 0)
        {
            await _actions.MarkReadAsync(accountId, back, false, cancellationToken).ConfigureAwait(false);
        }

        return back.Count;
    }

    /// <summary>The snoozed messages whose time has come, every account: back in their list, unread.</summary>
    public async Task<int> WakeDueAsync(CancellationToken cancellationToken) => (await WakeAsync(cancellationToken).ConfigureAwait(false)).Back;

    /// <summary>
    /// The snoozed messages whose time has come, every account: back in their list, unread. Those that asked to
    /// remind only if nobody replied, and were answered, are back as they were: no reminder.
    /// </summary>
    public async Task<SnoozeWake> WakeAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        var answered = 0;
        var due = await _store.GetDueSnoozesAsync(_time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        foreach (var group in due.Where(d => !d.Answered).GroupBy(d => d.AccountId))
        {
            total += await BringBackAsync(group.Key, [.. group.Select(d => d.Key)], cancellationToken).ConfigureAwait(false);
        }

        if (due.Where(d => d.Answered).Select(d => d.Key).ToList() is { Count: > 0 } quiet)
        {
            answered = (await _store.UnsnoozeAsync(quiet, cancellationToken).ConfigureAwait(false)).Count;
        }

        if (total > 0 || answered > 0)
        {
            LogWoken(total, answered);
        }

        return new SnoozeWake(total, answered);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} snoozed messages came back, {Answered} dropped because their conversation was answered")]
    private partial void LogWoken(int count, int answered);
}

/// <summary>What a wake-up did: messages back unread, and snoozes dropped because someone replied.</summary>
public readonly record struct SnoozeWake(int Back, int Answered);

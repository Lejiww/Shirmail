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

    /// <summary>When the next snoozed message comes back, of any account (null: none is snoozed).</summary>
    public Task<DateTimeOffset?> NextAsync(CancellationToken cancellationToken) => _store.GetNextSnoozeAsync(cancellationToken);

    /// <summary>Brings messages back now, unread. Returns how many came back.</summary>
    public async Task<int> BringBackAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken) =>
        (await BringBackThoseAsync(accountId, keys, cancellationToken).ConfigureAwait(false)).Count;

    private async Task<IReadOnlyList<MessageKey>> BringBackThoseAsync(AccountId accountId, IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken)
    {
        var back = await _store.UnsnoozeAsync(keys, cancellationToken).ConfigureAwait(false);
        if (back.Count > 0)
        {
            await _actions.MarkReadAsync(accountId, back, false, cancellationToken).ConfigureAwait(false);
        }

        return back;
    }

    /// <summary>The snoozed messages whose time has come, every account: back in their list, unread.</summary>
    public async Task<int> WakeDueAsync(CancellationToken cancellationToken) => (await WakeAsync(cancellationToken).ConfigureAwait(false)).Back;

    /// <summary>
    /// The snoozed messages whose time has come, every account: back in their list, unread. Those that asked to
    /// remind only if nobody replied, and were answered, are back as they were: no reminder.
    /// </summary>
    public async Task<SnoozeWake> WakeAsync(CancellationToken cancellationToken)
    {
        var answered = 0;
        var back = new List<(AccountId, IReadOnlyList<MessageKey>)>();
        var due = await _store.GetDueSnoozesAsync(_time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        foreach (var group in due.Where(d => !d.Answered).GroupBy(d => d.AccountId))
        {
            // Those that were still snoozed: another pass may have just brought some back, and told them.
            var keys = await BringBackThoseAsync(group.Key, [.. group.Select(d => d.Key)], cancellationToken).ConfigureAwait(false);
            if (keys.Count > 0)
            {
                back.Add((group.Key, keys));
            }
        }

        if (due.Where(d => d.Answered).Select(d => d.Key).ToList() is { Count: > 0 } quiet)
        {
            answered = (await _store.UnsnoozeAsync(quiet, cancellationToken).ConfigureAwait(false)).Count;
        }

        var woken = new SnoozeWake(back, answered);
        if (woken.Back > 0 || answered > 0)
        {
            LogWoken(woken.Back, answered);
        }

        return woken;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} snoozed messages came back, {Answered} dropped because their conversation was answered")]
    private partial void LogWoken(int count, int answered);
}

/// <summary>What a wake-up did: messages back unread, by account, and snoozes dropped because someone replied.</summary>
public sealed record SnoozeWake(IReadOnlyList<(AccountId Account, IReadOnlyList<MessageKey> Keys)> Messages, int Answered)
{
    public int Back => Messages.Sum(m => m.Keys.Count);
}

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
        _store.SnoozeAsync(keys, until, cancellationToken);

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
    public async Task<int> WakeDueAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        foreach (var group in (await _store.GetDueSnoozesAsync(_time.GetUtcNow(), cancellationToken).ConfigureAwait(false)).GroupBy(d => d.AccountId))
        {
            total += await BringBackAsync(group.Key, [.. group.Select(d => d.Key)], cancellationToken).ConfigureAwait(false);
        }

        if (total > 0)
        {
            LogWoken(total);
        }

        return total;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} snoozed messages came back")]
    private partial void LogWoken(int count);
}

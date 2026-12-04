// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Compose;

/// <summary>User decisions on outbox items that need attention (failed or uncertain).</summary>
public sealed class OutboxActions
{
    private readonly IOutboxStore _outbox;
    private readonly OutboxProcessor _processor;

    public OutboxActions(IOutboxStore outbox, OutboxProcessor processor)
    {
        _outbox = outbox;
        _processor = processor;
    }

    public Task<IReadOnlyList<OutboxItem>> ListAsync(AccountId accountId, CancellationToken cancellationToken) => _outbox.ListAsync(accountId, cancellationToken);

    /// <summary>
    /// Sends again a failed or uncertain message (the user accepts a possible duplicate). Null when the
    /// message is no longer failed or uncertain (sent, being sent, queued or removed meanwhile): the
    /// state is checked and changed in one step by the store, so two retries never queue it twice.
    /// </summary>
    public async Task<OutboxDelivery?> RetryAsync(long id, CancellationToken cancellationToken)
    {
        var item = await _outbox.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (item is not { State: OutboxState.Failed or OutboxState.Uncertain }
            || !await _outbox.TryRequeueAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return await _processor.SendPendingAsync(item.AccountId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The user checked that an uncertain message was delivered: remove it from the outbox.</summary>
    public async Task<bool> ConfirmDeliveredAsync(long id, CancellationToken cancellationToken)
    {
        var item = await _outbox.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (item is not { State: OutboxState.Uncertain })
        {
            return false;
        }

        await _outbox.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Removes a message that will not be sent (failed, uncertain or still queued).</summary>
    public async Task<bool> DiscardAsync(long id, CancellationToken cancellationToken)
    {
        var item = await _outbox.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (item is null || item.State == OutboxState.Sending)
        {
            return false;
        }

        await _outbox.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task<int> RecoverInterruptedAsync(CancellationToken cancellationToken) => _outbox.RecoverInterruptedAsync(cancellationToken);
}

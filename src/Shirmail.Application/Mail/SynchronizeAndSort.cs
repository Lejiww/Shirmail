// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>
/// What a synchronization followed by the sorting of the new mail did.
/// <see cref="SortedBySenders"/> counts the messages the sender lists moved (blocked senders to Spam, allowed ones
/// back to the inbox); <see cref="HandledByRules"/> the messages a rule acted on; <see cref="CleanedUp"/> the
/// messages the automatic clean-up of folders handled.
/// </summary>
public sealed record SortedSyncReport(SyncReport Report, int SortedBySenders = 0, int HandledByRules = 0, int CleanedUp = 0)
{
    /// <summary>What the rules did: the notifications they asked for, the new messages they moved.</summary>
    public RulesPass Rules { get; init; } = RulesPass.None;

    /// <summary>
    /// The new messages the sorting has seen: the user can be told about those still in the inbox. One read since then
    /// waits for the next sorting, which may move or silence it.
    /// </summary>
    public IReadOnlyList<MessageKey> Arrivals { get; init; } = [];

    /// <summary>Every message moved or changed by the sorting.</summary>
    public int Sorted => SortedBySenders + HandledByRules + CleanedUp;
}

/// <summary>
/// Use case: synchronizes an account, then sorts its mail with the blocked and allowed senders, the user's rules
/// and the automatic clean-up of folders (once a day). Every path that brings new mail (a pass, the unified inbox,
/// a message announced by IMAP IDLE) goes through it, so that no new message escapes the sorting.
/// The sorting works on the local cache and the offline queue: it runs even when the server could not be reached.
/// </summary>
public sealed class SynchronizeAndSort
{
    private readonly SynchronizeAccount _sync;
    private readonly SenderLists? _senders;
    private readonly MailRules? _rules;
    private readonly AccountLocks _locks;

    public SynchronizeAndSort(SynchronizeAccount sync, SenderLists? senders = null, MailRules? rules = null, AccountLocks? locks = null)
    {
        ArgumentNullException.ThrowIfNull(sync);
        _sync = sync;
        _senders = senders;
        _rules = rules;
        _locks = locks ?? AccountLocks.Shared;
    }

    /// <summary>One pass on <paramref name="folderId"/> (INBOX by default), then the sorting of the account.</summary>
    public async Task<SortedSyncReport> ExecuteAsync(AccountId accountId, FolderId? folderId, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        var report = await _sync.ExecuteAsync(accountId, folderId, progress, cancellationToken).ConfigureAwait(false);
        var sorted = await SortAsync(accountId, cancellationToken).ConfigureAwait(false);
        return sorted with { Report = report };
    }

    public Task<SortedSyncReport> ExecuteAsync(AccountId accountId, CancellationToken cancellationToken) =>
        ExecuteAsync(accountId, null, null, cancellationToken);

    /// <summary>
    /// Sorts the mail already in the cache: the sender lists first, then the rules on the newest inbox messages,
    /// then the automatic clean-up. Used after each synchronization and when the sender lists change.
    /// </summary>
    public async Task<SortedSyncReport> SortAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        IReadOnlyList<MessageKey> arrivals;
        int senders;
        var rules = RulesPass.None;

        // One at a time: the messages another pass is sorting are not sorted until it ends.
        var gate = _locks.For(accountId, AccountWork.Sorting);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            arrivals = await _sync.GetArrivalsAsync(accountId, cancellationToken).ConfigureAwait(false);
            senders = _senders is { } lists ? await lists.SortAsync(accountId, cancellationToken).ConfigureAwait(false) : 0;
            if (_rules is not null)
            {
                rules = await _rules.ApplyRulesAsync(accountId, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }

        var cleanedUp = _rules is null ? 0 : await _rules.RunPoliciesAsync(accountId, cancellationToken).ConfigureAwait(false);
        return new SortedSyncReport(new SyncReport(SyncStatus.Success), senders, rules.Handled, cleanedUp) { Rules = rules, Arrivals = arrivals };
    }
}

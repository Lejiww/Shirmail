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
    /// <summary>What the rules did: the notifications they asked for, the messages they silenced.</summary>
    public RulesPass Rules { get; init; } = RulesPass.None;

    /// <summary>Every message moved or changed by the sorting.</summary>
    public int Sorted => SortedBySenders + HandledByRules + CleanedUp;

    /// <summary>
    /// New messages worth a notification: those of blocked senders went to Spam, and those a rule silenced, sent to
    /// the Trash or to Spam, are not counted.
    /// </summary>
    public int NewMessagesToNotify => Math.Max(0, Report.NewMessages - SortedBySenders - Rules.Silenced);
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

    public SynchronizeAndSort(SynchronizeAccount sync, SenderLists? senders = null, MailRules? rules = null)
    {
        ArgumentNullException.ThrowIfNull(sync);
        _sync = sync;
        _senders = senders;
        _rules = rules;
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
        var senders = _senders is { } lists ? await lists.SortAsync(accountId, cancellationToken).ConfigureAwait(false) : 0;
        var (rules, cleanedUp) = (RulesPass.None, 0);
        if (_rules is { } mailRules)
        {
            rules = await mailRules.ApplyRulesAsync(accountId, cancellationToken).ConfigureAwait(false);
            cleanedUp = await mailRules.RunPoliciesAsync(accountId, cancellationToken).ConfigureAwait(false);
        }

        return new SortedSyncReport(new SyncReport(SyncStatus.Success), senders, rules.Handled, cleanedUp) { Rules = rules };
    }
}

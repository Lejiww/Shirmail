// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Mail;

/// <summary>Why <see cref="WatchInbox.RunAsync"/> stopped watching.</summary>
public enum WatchEnd
{
    /// <summary>The server does not support IMAP IDLE: periodic synchronization alone applies.</summary>
    Unsupported,

    /// <summary>Credentials are missing or must be renewed: synchronization reports it to the user.</summary>
    NeedsUser,

    /// <summary>The account no longer exists.</summary>
    AccountNotFound,
}

/// <summary>
/// Use case: be told as soon as the INBOX of an account changes (IMAP IDLE, RFC 2177), on a connection
/// of its own. Each change calls <c>onChange</c>, which synchronizes. Network or server failures, and
/// unexpected ones (logged by type), are retried after 30 s, 1, 2, 4 then 5 minutes at most. Periodic synchronization stays in place in any
/// case: watching only makes new mail arrive sooner.
/// </summary>
public sealed partial class WatchInbox
{
    /// <summary>IDLE is renewed well before the 29 minutes after which servers may drop it.</summary>
    public static readonly TimeSpan RenewEvery = TimeSpan.FromMinutes(9);

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    private readonly MailAccess _access;
    private readonly TimeProvider _time;
    private readonly ILogger<WatchInbox> _logger;

    public WatchInbox(MailAccess access, TimeProvider time, ILogger<WatchInbox> logger)
    {
        _access = access;
        _time = time;
        _logger = logger;
    }

    /// <summary>Watches until cancelled (throws <see cref="OperationCanceledException"/>) or until watching cannot work.</summary>
    public async Task<WatchEnd> RunAsync(AccountId accountId, Func<CancellationToken, Task> onChange, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onChange);
        var failures = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var change = InboxChange.Unsupported;
            SyncReport report;
            try
            {
                report = await _access.RunAsync(
                    accountId,
                    async (_, session, ct) =>
                    {
                        change = await session.WaitForInboxChangeAsync(RenewEvery, ct).ConfigureAwait(false);
                        return new SyncReport(SyncStatus.Success);
                    },
                    cancellationToken).ConfigureAwait(false);
                if (report.Succeeded && change != InboxChange.Unsupported)
                {
                    failures = 0;
                    LogChange(accountId);
                    await onChange(cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // A failure nobody expected (a bug, the local storage) must not stop watching while Shirmail runs.
                LogUnexpected(accountId, ex.GetType().Name);
                report = new SyncReport(SyncStatus.ServerError);
            }

            switch (report.Status)
            {
                case SyncStatus.Success:
                    LogUnsupported(accountId);
                    return WatchEnd.Unsupported;
                case SyncStatus.AccountNotFound:
                    return WatchEnd.AccountNotFound;
                case SyncStatus.ServerError:
                    failures++;
                    await Task.Delay(RetryDelay(failures), _time, cancellationToken).ConfigureAwait(false);
                    continue;
                default:
                    return WatchEnd.NeedsUser;
            }
        }
    }

    internal static TimeSpan RetryDelay(int failures) =>
        TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, Math.Min(Math.Max(failures, 1) - 1, 4)), MaxRetryDelay.TotalSeconds));

    [LoggerMessage(Level = LogLevel.Information, Message = "INBOX change announced by the server for account {AccountId}")]
    private partial void LogChange(AccountId accountId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Watching the INBOX of account {AccountId} failed ({ExceptionType}); tried again later")]
    private partial void LogUnexpected(AccountId accountId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Information, Message = "IMAP IDLE not supported for account {AccountId}; periodic synchronization only")]
    private partial void LogUnsupported(AccountId accountId);
}

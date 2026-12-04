// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Application.Mail;

/// <summary>Where a step of a job stands: to do, done, given up.</summary>
public enum QueueStep
{
    /// <summary>Not asked for this job.</summary>
    None,
    Pending,
    Done,
    Failed,
}

/// <summary>
/// One mailing list to leave and/or whose messages go to the Trash, kept on disk until done: it survives closing
/// the window and quitting Shirmail. Jobs confirmed together form a batch, reported once when all are over.
/// </summary>
public sealed record UnsubscribeJob(
    long Id,
    Guid Batch,
    AccountId AccountId,
    string Sender,
    string Title,
    string? ListUnsubscribe,
    bool OneClick,
    string MailSubject,
    QueueStep Unsubscribe,
    QueueStep Delete,
    int Attempts,
    DateTimeOffset CreatedAt)
{
    /// <summary>Messages moved to the Trash by this job.</summary>
    public int Trashed { get; init; }

    public UnsubscribeOptions Options => UnsubscribeOptions.Parse(ListUnsubscribe, OneClick);

    public bool IsOver => Unsubscribe is not QueueStep.Pending && Delete is not QueueStep.Pending;
}

/// <summary>What a batch did, once every job of it is over.</summary>
public sealed record UnsubscribeBatchResult(Guid Batch, AccountId AccountId, IReadOnlyList<UnsubscribeJob> Jobs)
{
    public int Left => Jobs.Count(j => j.Unsubscribe == QueueStep.Done);

    public int Failed => Jobs.Count(j => j.Unsubscribe == QueueStep.Failed || j.Delete == QueueStep.Failed);

    public int Trashed => Jobs.Sum(j => j.Trashed);
}

/// <summary>A request of the user, before it becomes a job.</summary>
public sealed record UnsubscribeRequest(Subscription Subscription, string Title, bool Unsubscribe, bool Delete);

public interface IUnsubscribeQueueStore
{
    Task AddAsync(IReadOnlyList<UnsubscribeJob> jobs, CancellationToken cancellationToken);

    /// <summary>Every job not reported yet, oldest first.</summary>
    Task<IReadOnlyList<UnsubscribeJob>> ListAsync(CancellationToken cancellationToken);

    Task UpdateAsync(UnsubscribeJob job, CancellationToken cancellationToken);

    /// <summary>Forgets a batch once reported.</summary>
    Task RemoveBatchAsync(Guid batch, CancellationToken cancellationToken);
}

/// <summary>
/// The background queue of unsubscribes and Trash moves of mailing lists. Requests are written to disk first, then
/// done one by one by <see cref="RunAsync"/> while Shirmail is open (at the next start otherwise). A one-click
/// request or an email refused, or the server out of reach, is tried again later, three times in all. Web pages
/// are not queued: the user opens them at once, they need the browser. Events come from a background thread.
/// </summary>
public sealed partial class UnsubscribeWorker : IDisposable
{
    public const int MaxAttempts = 3;

    private readonly IUnsubscribeQueueStore _store;
    private readonly Unsubscriber _unsubscriber;
    private readonly MailboxCleanup _cleanup;
    private readonly IAccountRepository _accounts;
    private readonly TimeProvider _time;
    private readonly ILogger<UnsubscribeWorker> _logger;
    private readonly SemaphoreSlim _signal = new(0);

    public UnsubscribeWorker(IUnsubscribeQueueStore store, Unsubscriber unsubscriber, MailboxCleanup cleanup, IAccountRepository accounts, TimeProvider time, ILogger<UnsubscribeWorker> logger)
    {
        _store = store;
        _unsubscriber = unsubscriber;
        _cleanup = cleanup;
        _accounts = accounts;
        _time = time;
        _logger = logger;
    }

    /// <summary>How long a failed attempt waits before the next one.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>A job moved on (one step done, failed or retried).</summary>
    public event EventHandler<UnsubscribeJob>? JobChanged;

    /// <summary>Every job of a batch is over: it is reported once, then forgotten.</summary>
    public event EventHandler<UnsubscribeBatchResult>? BatchCompleted;

    /// <summary>Writes the requests to disk as one batch and wakes the queue up.</summary>
    public async Task<IReadOnlyList<UnsubscribeJob>> EnqueueAsync(AccountId accountId, IReadOnlyList<UnsubscribeRequest> requests, string defaultMailSubject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var batch = Guid.NewGuid();
        var now = _time.GetUtcNow();
        List<UnsubscribeJob> jobs = [.. requests
            .Where(r => r.Unsubscribe || r.Delete)
            .Select(r =>
            {
                var options = r.Subscription.Options;
                var queued = r.Unsubscribe && options.Best is UnsubscribeWay.OneClick or UnsubscribeWay.Mail;
                return new UnsubscribeJob(
                    0, batch, accountId, r.Subscription.Sender.Address, r.Title,
                    r.Subscription.Sender.ListUnsubscribe, r.Subscription.Sender.OneClickUnsubscribe,
                    string.IsNullOrWhiteSpace(options.MailSubject) ? defaultMailSubject : options.MailSubject,
                    queued ? QueueStep.Pending : QueueStep.None,
                    r.Delete ? QueueStep.Pending : QueueStep.None,
                    0, now);
            })
            .Where(j => !j.IsOver)];
        if (jobs.Count == 0)
        {
            return [];
        }

        await _store.AddAsync(jobs, cancellationToken).ConfigureAwait(false);
        LogQueued(jobs.Count);
        _signal.Release();
        return await PendingAsync(batch, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Jobs not over yet (all batches), to show them as waiting.</summary>
    public async Task<IReadOnlyList<UnsubscribeJob>> PendingAsync(CancellationToken cancellationToken) =>
        [.. (await _store.ListAsync(cancellationToken).ConfigureAwait(false)).Where(j => !j.IsOver)];

    private async Task<IReadOnlyList<UnsubscribeJob>> PendingAsync(Guid batch, CancellationToken cancellationToken) =>
        [.. (await _store.ListAsync(cancellationToken).ConfigureAwait(false)).Where(j => j.Batch == batch)];

    /// <summary>Wakes the queue up now (a retry is waiting, the network came back).</summary>
    public void Wake() => _signal.Release();

    /// <summary>Processes the queue until cancelled: what is left from last time first, then what comes in.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            bool retryLater;
            try
            {
                retryLater = await ProcessPendingAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // An unexpected failure (storage, a bug) must not stop the queue while Shirmail runs.
                LogPassFailed(ex.GetType().Name);
                retryLater = true;
            }

            if (retryLater)
            {
                await _signal.WaitAsync(RetryDelay, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _signal.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>One pass over the jobs not over; true when some wait for another attempt.</summary>
    public async Task<bool> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var all = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var job in all.Where(j => !j.IsOver))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var done = await ProcessAsync(job, cancellationToken).ConfigureAwait(false);
            await _store.UpdateAsync(done, cancellationToken).ConfigureAwait(false);
            JobChanged?.Invoke(this, done);
        }

        all = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var batch in all.GroupBy(j => j.Batch).Where(b => b.All(j => j.IsOver)))
        {
            var jobs = batch.ToList();
            await _store.RemoveBatchAsync(batch.Key, cancellationToken).ConfigureAwait(false);
            LogBatchDone(jobs.Count);
            BatchCompleted?.Invoke(this, new UnsubscribeBatchResult(batch.Key, jobs[0].AccountId, jobs));
        }

        return all.Any(j => !j.IsOver);
    }

    private async Task<UnsubscribeJob> ProcessAsync(UnsubscribeJob job, CancellationToken cancellationToken)
    {
        var failed = false;
        if (job.Unsubscribe == QueueStep.Pending)
        {
            var left = await LeaveAsync(job, cancellationToken).ConfigureAwait(false);
            job = left ? job with { Unsubscribe = QueueStep.Done } : job;
            failed |= !left;
        }

        if (job.Delete == QueueStep.Pending)
        {
            var (trashed, count) = await TrashAsync(job, cancellationToken).ConfigureAwait(false);
            job = job with { Trashed = job.Trashed + count, Delete = trashed ? QueueStep.Done : QueueStep.Pending };
            failed |= !trashed;
        }

        if (!failed)
        {
            return job;
        }

        var attempts = job.Attempts + 1;
        LogAttemptFailed(attempts);
        return attempts < MaxAttempts
            ? job with { Attempts = attempts }
            : job with
            {
                Attempts = attempts,
                Unsubscribe = job.Unsubscribe == QueueStep.Pending ? QueueStep.Failed : job.Unsubscribe,
                Delete = job.Delete == QueueStep.Pending ? QueueStep.Failed : job.Delete,
            };
    }

    private async Task<bool> LeaveAsync(UnsubscribeJob job, CancellationToken cancellationToken)
    {
        var options = job.Options;
        switch (options.Best)
        {
            case UnsubscribeWay.OneClick:
                return (await _unsubscriber.OneClickAsync(options, cancellationToken).ConfigureAwait(false)).Done;
            case UnsubscribeWay.Mail:
                if (await _accounts.GetAsync(job.AccountId, cancellationToken).ConfigureAwait(false) is not { } account)
                {
                    return false;
                }

                return (await _unsubscriber.SendMailAsync(account, options, job.MailSubject, cancellationToken).ConfigureAwait(false)).Done;
            default:
                return false;
        }
    }

    /// <summary>
    /// Every message of the received mail whose sender is exactly the list's address goes to the
    /// Trash; starred messages are spared.
    /// </summary>
    private async Task<(bool Done, int Count)> TrashAsync(UnsubscribeJob job, CancellationToken cancellationToken)
    {
        var folders = await _cleanup.DefaultFoldersAsync(job.AccountId, cancellationToken).ConfigureAwait(false);
        var target = new CleanupTarget(job.AccountId, [.. folders.Select(f => f.Id)], new MailSearch { From = job.Sender, FromExact = true, ExcludeFlagged = true });
        var result = await _cleanup.ApplyAsync(target, CleanupAction.Trash, null, cancellationToken).ConfigureAwait(false);
        return (result.Succeeded && !result.MissingFolder, result.Done);
    }

    public void Dispose() => _signal.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Unsubscribe queue: {Count} jobs added")]
    private partial void LogQueued(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Unsubscribe queue: batch of {Count} jobs over")]
    private partial void LogBatchDone(int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unsubscribe queue: a pass failed ({ExceptionType}), tried again later")]
    private partial void LogPassFailed(string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unsubscribe queue: attempt {Attempt} failed, tried again later")]
    private partial void LogAttemptFailed(int attempt);
}

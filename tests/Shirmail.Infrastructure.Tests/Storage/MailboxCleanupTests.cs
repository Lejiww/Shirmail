// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>The big clean-up, against the real cache and a scripted server: counted, applied by batches, flagged spared.</summary>
public sealed class MailboxCleanupTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;
    private SynchronizeAccount _sync = null!;
    private MailboxCleanup _cleanup = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server.AddFolder("Trash", SpecialFolder.Trash);
        _server.AddFolder("Junk", SpecialFolder.Junk);
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        var processor = new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        _sync = new SynchronizeAccount(access, _db.Mail, processor, NullLogger<SynchronizeAccount>.Instance);
        _cleanup = new MailboxCleanup(access, _db.Mail, TimeProvider.System, NullLogger<MailboxCleanup>.Instance);

        var old = DateTimeOffset.UtcNow.AddDays(-400);
        for (var i = 0; i < 10; i++)
        {
            _server["INBOX"].Add($"Promo {i}", old.AddDays(i), from: "promo@shop.test", flags: i == 0 ? MessageMarks.Flagged : MessageMarks.None);
        }

        for (var i = 0; i < 5; i++)
        {
            _server["INBOX"].Add($"Letter {i}", DateTimeOffset.UtcNow.AddDays(-i), from: "news@letter.test", flags: MessageMarks.Seen);
        }

        _server["INBOX"].Add("Holiday photos", DateTimeOffset.UtcNow.AddDays(-30), new string('x', 300_000), from: "ada@friends.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private async Task<MailFolder> FolderAsync(SpecialFolder role) => (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == role);

    private async Task<CleanupTarget> InboxTargetAsync(MailSearch criteria) => new(_account.Id, [(await FolderAsync(SpecialFolder.Inbox)).Id], criteria);

    [Fact]
    public async Task A_sender_is_counted_then_moved_to_the_trash_flagged_messages_spared()
    {
        var target = await InboxTargetAsync(new MailSearch { From = "promo@shop.test" });
        Assert.Equal((SyncStatus.Success, 9), await _cleanup.CountAsync(target, Ct));

        var progress = new List<int>();
        var result = await _cleanup.ApplyAsync(target, CleanupAction.Trash, new SyncProgress(progress), Ct);
        Assert.True(result.Succeeded);
        Assert.Equal((9, 9), (result.Done, result.Total));
        Assert.Equal(9, progress[^1]);
        Assert.Equal(9, _server["Trash"].Messages.Count);
        Assert.Single(_server["INBOX"].Messages.Values, m => m.Message.From?.Address == "promo@shop.test");

        var cached = await _db.Mail.GetMessagesAsync((await FolderAsync(SpecialFolder.Inbox)).Id, 0, 100, false, Ct);
        Assert.Equal(["Promo 0"], cached.Where(m => m.From?.Address == "promo@shop.test").Select(m => m.Subject));
    }

    [Fact]
    public async Task Old_messages_are_marked_read_on_the_server_and_here()
    {
        var target = await InboxTargetAsync(new MailSearch { Before = DateTimeOffset.UtcNow.AddDays(-365), ExcludeFlagged = false });
        var result = await _cleanup.ApplyAsync(target, CleanupAction.MarkRead, null, Ct);
        Assert.Equal(10, result.Done);
        Assert.All(_server["INBOX"].Messages.Values.Where(m => m.Message.Subject.StartsWith("Promo", StringComparison.Ordinal)), m => Assert.True(m.Message.Flags.HasFlag(MessageMarks.Seen)));
        var cached = await _db.Mail.GetMessagesAsync((await FolderAsync(SpecialFolder.Inbox)).Id, 0, 100, true, Ct);
        Assert.Equal(["Holiday photos"], cached.Select(m => m.Subject));
    }

    [Fact]
    public async Task Without_an_archive_folder_nothing_is_done_and_that_is_said()
    {
        var result = await _cleanup.ApplyAsync(await InboxTargetAsync(new MailSearch { From = "promo" }), CleanupAction.Archive, null, Ct);
        Assert.True(result.MissingFolder);
        Assert.Equal(0, result.Done);
        Assert.Equal(16, _server["INBOX"].Messages.Count);
    }

    [Fact]
    public async Task The_mailbox_is_analysed_by_sender_size_age_and_its_quota_read()
    {
        _server.Quota = new MailQuota(12L * 1024 * 1024 * 1024, 15L * 1024 * 1024 * 1024);
        var reads = new List<AnalysisProgress>();
        var folders = await _cleanup.DefaultFoldersAsync(_account.Id, Ct);
        Assert.DoesNotContain(folders, f => f.Role is SpecialFolder.Trash or SpecialFolder.Junk);

        var (status, analysis) = await _cleanup.AnalyzeAsync(_account.Id, [.. folders.Select(f => f.Id)], new SyncProgress<AnalysisProgress>(reads), Ct);
        Assert.Equal(SyncStatus.Success, status);
        Assert.Equal(16, analysis!.Total);
        Assert.Equal(new AnalysisProgress(16, 16), reads[^1]);
        Assert.Equal(["promo@shop.test", "news@letter.test", "ada@friends.test"], analysis.Senders.Select(s => s.Address));
        Assert.Equal(10, analysis.Senders[0].Unread);
        Assert.NotNull(analysis.Senders[1].ListUnsubscribe);
        Assert.True(analysis.Senders[1].OneClickUnsubscribe);
        Assert.Equal("Holiday photos", analysis.Largest[0].Digest.Subject);
        Assert.Equal(10, analysis.UnreadByAgeYears[1]);

        var quota = await _cleanup.GetQuotaAsync(_account.Id, Ct);
        Assert.Equal(0.8, quota!.Ratio, 2);

        var largest = analysis.Largest[0];
        var removed = await _cleanup.ApplyToAsync(_account.Id, largest.FolderId, [largest.Digest.Uid], CleanupAction.Trash, Ct);
        Assert.Equal(1, removed.Done);
        Assert.Contains(_server["Trash"].Messages.Values, m => m.Message.Subject == "Holiday photos");
    }

    [Fact]
    public async Task Messages_read_before_the_folder_was_rebuilt_are_left_alone()
    {
        var folders = await _cleanup.DefaultFoldersAsync(_account.Id, Ct);
        var (_, analysis) = await _cleanup.AnalyzeAsync(_account.Id, [.. folders.Select(f => f.Id)], null, Ct);
        var largest = analysis!.Largest[0];
        Assert.Equal(_server["INBOX"].UidValidity, largest.UidValidity);

        _server["INBOX"].Reset(newValidity: 4242); // the same UIDs now mean other messages
        var removed = await _cleanup.ApplyToAsync(_account.Id, largest.FolderId, largest.UidValidity, [largest.Digest.Uid], CleanupAction.Trash, Ct);
        var trashed = await _cleanup.TrashAsync(_account.Id, [largest], null, Ct);

        Assert.True(removed.Stale);
        Assert.False(removed.Succeeded);
        Assert.Equal(0, removed.Done);
        Assert.True(trashed.Stale);
        Assert.Empty(_server["Trash"].Messages);
    }

    [Fact]
    public async Task An_exact_sender_search_keeps_only_that_address()
    {
        _server["INBOX"].Add("Other promo", from: "vip-promo@shop.test");
        _server["INBOX"].Add("Same, other case", from: "PROMO@shop.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);

        var loose = await InboxTargetAsync(new MailSearch { From = "promo@shop.test" });
        var exact = await InboxTargetAsync(new MailSearch { From = "promo@shop.test", FromExact = true });

        Assert.Equal((SyncStatus.Success, 11), await _cleanup.CountAsync(loose, Ct));
        Assert.Equal((SyncStatus.Success, 10), await _cleanup.CountAsync(exact, Ct)); // flagged one spared
        var result = await _cleanup.ApplyAsync(exact, CleanupAction.Trash, null, Ct);
        Assert.Equal(10, result.Done);
        Assert.Contains(_server["INBOX"].Messages.Values, m => m.Message.Subject == "Other promo");
        Assert.Contains(_server["INBOX"].Messages.Values, m => m.Message.Subject == "Promo 0"); // flagged
    }

    [Fact]
    public async Task The_unsubscribe_queue_trashes_only_the_exact_sender_and_survives_a_failing_pass()
    {
        _server["INBOX"].Add("Other promo", from: "vip-promo@shop.test");
        await _sync.ExecuteAsync(_account.Id, null, Ct);
        var queue = new FlakyQueue();
        using var worker = new UnsubscribeWorker(queue, null!, _cleanup, _db.Accounts, TimeProvider.System, NullLogger<UnsubscribeWorker>.Instance) { RetryDelay = TimeSpan.FromMilliseconds(20) };
        var sender = new SenderStats("promo@shop.test", null, 10, 0, 0, DateTimeOffset.UtcNow);
        await worker.EnqueueAsync(_account.Id, [new UnsubscribeRequest(new Subscription(sender, []), "Promo", Unsubscribe: false, Delete: true)], "unsubscribe", Ct);
        var completed = new TaskCompletionSource<UnsubscribeBatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.BatchCompleted += (_, batch) => completed.TrySetResult(batch);
        queue.FailuresLeft = 1;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = worker.RunAsync(stop.Token);
        var result = await completed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        Assert.Equal(9, result.Trashed);
        Assert.Contains(_server["INBOX"].Messages.Values, m => m.Message.Subject == "Other promo");
        Assert.Contains(_server["INBOX"].Messages.Values, m => m.Message.Subject == "Promo 0"); // flagged
        Assert.Equal(0, queue.FailuresLeft);
    }

    [Fact]
    public async Task A_clean_up_waits_for_the_mailbox_lock_of_the_instance_it_shares()
    {
        var locks = new AccountLocks();
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        var cleanup = new MailboxCleanup(access, _db.Mail, TimeProvider.System, NullLogger<MailboxCleanup>.Instance, locks);
        var held = locks.For(_account.Id, AccountWork.Mailbox);
        await held.WaitAsync(Ct);

        var counting = cleanup.CountAsync(await InboxTargetAsync(new MailSearch { From = "promo@shop.test" }), Ct);
        await Task.Delay(100, Ct);
        Assert.False(counting.IsCompleted); // a synchronization holds the mailbox

        held.Release();
        Assert.Equal((SyncStatus.Success, 9), await counting);
    }

    /// <summary>A queue in memory whose reads fail a given number of times.</summary>
    private sealed class FlakyQueue : IUnsubscribeQueueStore
    {
        private readonly List<UnsubscribeJob> _jobs = [];
        private long _next;

        public int FailuresLeft { get; set; }

        public Task AddAsync(IReadOnlyList<UnsubscribeJob> jobs, CancellationToken cancellationToken)
        {
            lock (_jobs)
            {
                _jobs.AddRange(jobs.Select(j => j with { Id = ++_next }));
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<UnsubscribeJob>> ListAsync(CancellationToken cancellationToken)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new InvalidOperationException("storage unavailable");
            }

            lock (_jobs)
            {
                return Task.FromResult<IReadOnlyList<UnsubscribeJob>>([.. _jobs]);
            }
        }

        public Task UpdateAsync(UnsubscribeJob job, CancellationToken cancellationToken)
        {
            lock (_jobs)
            {
                _jobs[_jobs.FindIndex(j => j.Id == job.Id)] = job;
            }

            return Task.CompletedTask;
        }

        public Task RemoveBatchAsync(Guid batch, CancellationToken cancellationToken)
        {
            lock (_jobs)
            {
                _jobs.RemoveAll(j => j.Batch == batch);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class SyncProgress(List<int> values) : IProgress<int>
    {
        public void Report(int value) => values.Add(value);
    }

    private sealed class SyncProgress<T>(List<T> values) : IProgress<T>
    {
        public void Report(T value) => values.Add(value);
    }
}

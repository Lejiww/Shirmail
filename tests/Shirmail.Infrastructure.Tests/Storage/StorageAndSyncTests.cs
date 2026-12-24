// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

public sealed class StorageAndSyncTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private SynchronizeAccount Sync(string? password = "pw")
    {
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault(password)), _server, NullLogger<MailAccess>.Instance);
        return new SynchronizeAccount(access, _db.Mail, new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance), NullLogger<SynchronizeAccount>.Instance);
    }

    private MailQueries Queries() => new(_db.Mail, new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance));

    private async Task<MailFolder> InboxAsync() => (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);

    [Fact]
    public async Task Database_is_migrated_to_the_latest_version()
    {
        Assert.Equal(SqliteDatabase.LatestVersion, await _db.Database.GetSchemaVersionAsync(Ct));
        Assert.True(File.Exists(_db.Path));
    }

    [Fact]
    public async Task Accounts_round_trip_without_any_secret_column()
    {
        var pinned = _account with { Incoming = _account.Incoming.WithPinnedCertificate(new string('A', 64)), ColorIndex = 2, SortOrder = 5, NotifyNewMail = false };
        await _db.Accounts.UpdateAsync(pinned, Ct);
        var loaded = await _db.Accounts.GetAsync(_account.Id, Ct);
        Assert.Equal(pinned, loaded);

        await using var connection = await _db.Database.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(name) FROM pragma_table_info('accounts');";
        var columns = (string)(await command.ExecuteScalarAsync(Ct))!;
        Assert.DoesNotContain("password", columns, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", columns, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_notification_settings_of_an_account_are_kept_and_unreadable_ones_count_as_none()
    {
        Assert.Null((await _db.Accounts.GetAsync(_account.Id, Ct))!.Notifications);
        var own = _account with { Notifications = new AccountNotifications { NewMailDetail = NotificationDetail.Everything, NewMailSeconds = 30, Reminders = false, ReminderDetail = ReminderDetail.When, ReminderSeconds = 20, Rules = false, RuleSeconds = 0 } };
        await _db.Accounts.UpdateAsync(own, Ct);
        Assert.Equal(own, await _db.Accounts.GetAsync(_account.Id, Ct));

        await using var connection = await _db.Database.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT notifications FROM accounts;";
        Assert.Contains("\"newMailDetail\":\"Everything\"", (string)(await command.ExecuteScalarAsync(Ct))!, StringComparison.Ordinal);

        command.CommandText = "UPDATE accounts SET notifications = '{\"newMailDetail\":\"LevelOfALaterVersion\"}';";
        await command.ExecuteNonQueryAsync(Ct);
        Assert.Equal(_account, await _db.Accounts.GetAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task First_sync_lists_folders_and_caches_newest_messages_first()
    {
        for (var i = 0; i < 30; i++)
        {
            _server["INBOX"].Add($"Message {i}");
        }

        var report = await Sync().ExecuteAsync(_account.Id, null, Ct);

        Assert.True(report.Succeeded);
        var folders = await _db.Mail.GetFoldersAsync(_account.Id, Ct);
        Assert.Equal(["INBOX", "Sent", "Clients"], folders.Select(f => f.Path));
        var messages = await Queries().GetMessagesAsync((await InboxAsync()).Id, 0, 10, Ct);
        Assert.Equal(10, messages.Count);
        Assert.Equal("Message 29", messages[0].Subject);
        Assert.Equal(30, (await InboxAsync()).TotalCount);
    }

    [Fact]
    public async Task Initial_window_is_bounded_and_older_messages_load_on_demand()
    {
        for (var i = 0; i < SynchronizeAccount.InitialWindow + 50; i++)
        {
            _server["INBOX"].Add($"M{i}");
        }

        await Sync().ExecuteAsync(_account.Id, null, Ct);
        var inbox = await InboxAsync();
        Assert.Equal(SynchronizeAccount.InitialWindow, (await _db.Mail.GetSyncStateAsync(inbox.Id, Ct)).CachedCount);

        var (report, added, hasMore) = await Sync().LoadOlderAsync(_account.Id, inbox.Id, 30, Ct);
        Assert.True(report.Succeeded);
        Assert.Equal(30, added);
        Assert.True(hasMore);

        (_, added, hasMore) = await Sync().LoadOlderAsync(_account.Id, inbox.Id, 30, Ct);
        Assert.Equal(20, added);
        Assert.False(hasMore);
    }

    [Fact]
    public async Task First_download_saves_and_reports_the_newest_messages_page_by_page()
    {
        for (var i = 0; i < 300; i++)
        {
            _server["INBOX"].Add($"M{i}");
        }

        var steps = new List<(SyncStep Step, int Saved, int Total, int Cached)>();
        var progress = new InlineProgress(p => steps.Add((p.Step, p.Saved, p.Total,
            p.FolderId is { } id ? _db.Mail.GetSyncStateAsync(id, Ct).GetAwaiter().GetResult().CachedCount : 0)));

        var report = await Sync().ExecuteAsync(_account.Id, null, progress, Ct);

        Assert.True(report.Succeeded);
        Assert.Equal(SyncStep.FoldersSaved, steps[0].Step);
        // Only the folder shown reports pages (Sent downloads silently); each page is in the cache when reported.
        Assert.Equal(
            [(SyncStep.MessagesSaved, 25, 300, 25), (SyncStep.MessagesSaved, 75, 300, 75), (SyncStep.MessagesSaved, 175, 300, 175), (SyncStep.MessagesSaved, 300, 300, 300)],
            steps.Skip(1));
        var newest = await Queries().GetMessagesAsync((await InboxAsync()).Id, 0, 1, Ct);
        Assert.Equal("M299", newest[0].Subject);
    }

    [Fact]
    public async Task Interrupted_first_download_continues_without_a_gap()
    {
        for (var i = 0; i < 300; i++)
        {
            _server["INBOX"].Add($"M{i}");
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new InlineProgress(p =>
        {
            if (p.Saved >= 75)
            {
                stop.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sync().ExecuteAsync(_account.Id, null, progress, stop.Token));
        var inbox = await InboxAsync();
        Assert.Equal(75, (await _db.Mail.GetSyncStateAsync(inbox.Id, Ct)).CachedCount);

        _server["INBOX"].Add("Arrived meanwhile");
        var report = await Sync().ExecuteAsync(_account.Id, null, Ct);
        Assert.True(report.Succeeded);
        var (_, added, hasMore) = await Sync().LoadOlderAsync(_account.Id, inbox.Id, 500, Ct);
        Assert.Equal(225, added);
        Assert.False(hasMore);

        var all = await Queries().GetMessagesAsync(inbox.Id, 0, 500, Ct);
        Assert.Equal(301, all.Count);
        Assert.Equal(301, all.Select(m => m.Subject).Distinct().Count());
    }

    /// <summary>Reports on the calling thread, unlike <see cref="Progress{T}"/>, so each step sees the cache as it was then.</summary>
    private sealed class InlineProgress(Action<SyncProgress> report) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => report(value);
    }

    [Fact]
    public async Task Incremental_sync_adds_new_messages_updates_flags_and_removes_expunged_ones()
    {
        var keep = _server["INBOX"].Add("Keep");
        var gone = _server["INBOX"].Add("Gone");
        await Sync().ExecuteAsync(_account.Id, null, Ct);

        _server["INBOX"].SetFlags(keep, MessageMarks.Seen | MessageMarks.Flagged);
        _server["INBOX"].Messages.Remove(gone);
        _server["INBOX"].Add("New");
        var report = await Sync().ExecuteAsync(_account.Id, null, Ct);

        Assert.Equal(1, report.NewMessages);
        var messages = await Queries().GetMessagesAsync((await InboxAsync()).Id, 0, 50, Ct);
        Assert.Equal(["New", "Keep"], messages.Select(m => m.Subject));
        Assert.True(messages.Single(m => m.Subject == "Keep").IsFlagged);
        Assert.False(messages.Single(m => m.Subject == "Keep").IsUnread);
    }

    private Task<Arrivals> ArrivalsAsync() => _db.Mail.GetArrivalsAsync(_account.Id, 3, Ct);

    [Fact]
    public async Task New_mail_of_the_inbox_waits_to_be_told_whoever_read_it()
    {
        _server["INBOX"].Add("Before");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        Assert.Empty((await ArrivalsAsync()).Keys);

        // Read by the list that opens, then by a pass that finds nothing more.
        _server["INBOX"].Add("One");
        _server["INBOX"].Add("Read elsewhere", flags: MessageMarks.Seen);
        Assert.Equal(2, (await Sync().SyncFolderNowAsync(_account.Id, (await InboxAsync()).Id, null, Ct)).NewMessages);
        Assert.Equal(0, (await Sync().ExecuteAsync(_account.Id, null, Ct)).NewMessages);

        var arrivals = await ArrivalsAsync();
        Assert.Equal(1, arrivals.Count);
        Assert.Equal("One", Assert.Single(arrivals.Newest).Subject);

        await _db.Mail.ForgetArrivalsAsync(arrivals.Keys, Ct);
        Assert.Empty((await ArrivalsAsync()).Keys);
    }

    [Fact]
    public async Task New_mail_read_or_removed_before_it_was_told_is_not_told()
    {
        _server["INBOX"].Add("Before");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        var read = _server["INBOX"].Add("Read later");
        var gone = _server["INBOX"].Add("Gone");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        Assert.Equal(["Gone", "Read later"], (await ArrivalsAsync()).Newest.Select(m => m.Subject));

        _server["INBOX"].SetFlags(read, MessageMarks.Seen);
        _server["INBOX"].Messages.Remove(gone);
        await Sync().ExecuteAsync(_account.Id, null, Ct);

        Assert.Equal(0, (await ArrivalsAsync()).Count);
    }

    [Fact]
    public async Task New_mail_in_an_inbox_left_empty_is_new_mail()
    {
        var last = _server["INBOX"].Add("Before");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        _server["INBOX"].Messages.Remove(last);
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        Assert.Empty(await Queries().GetMessagesAsync((await InboxAsync()).Id, 0, 50, Ct));

        _server["INBOX"].Add("After");
        var report = await Sync().ExecuteAsync(_account.Id, null, Ct);

        Assert.Equal(1, report.NewMessages);
        Assert.Equal("After", Assert.Single((await ArrivalsAsync()).Newest).Subject);
    }

    [Fact]
    public async Task New_mail_in_an_inbox_that_was_never_used_is_new_mail()
    {
        await Sync().ExecuteAsync(_account.Id, null, Ct);

        _server["INBOX"].Add("First");

        Assert.Equal(1, (await Sync().ExecuteAsync(_account.Id, null, Ct)).NewMessages);
        Assert.Equal(1, (await ArrivalsAsync()).Count);
    }

    [Fact]
    public async Task Mail_of_a_first_download_or_of_another_folder_is_not_new_mail()
    {
        _server.AddFolder("News", SpecialFolder.None);
        _server["INBOX"].Add("Before");
        _server["News"].Add("Old");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        var news = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Path == "News");
        await Sync().ExecuteAsync(_account.Id, news.Id, Ct);
        _server["News"].Add("Letter");
        await Sync().ExecuteAsync(_account.Id, news.Id, Ct);

        Assert.Empty((await ArrivalsAsync()).Keys);
    }

    private List<string> FlagReads()
    {
        lock (_server.Commands)
        {
            var reads = _server.Commands.Where(c => c.StartsWith("FLAGS", StringComparison.Ordinal)).ToList();
            _server.Commands.Clear();
            return reads;
        }
    }

    [Fact]
    public async Task Condstore_passes_read_only_the_changed_flags_and_still_see_expunged_and_new_messages()
    {
        _server.CondStore = true;
        var keep = _server["INBOX"].Add("Keep");
        _server["INBOX"].Add("Other", flags: MessageMarks.Seen);
        var gone = _server["INBOX"].Add("Gone");
        var sync = Sync();
        await sync.ExecuteAsync(_account.Id, null, Ct);
        await sync.ExecuteAsync(_account.Id, null, Ct);
        Assert.Equal(["FLAGS 1:*"], FlagReads());

        var known = _server["INBOX"].HighestModSeq;
        _server["INBOX"].SetFlags(keep, MessageMarks.Seen | MessageMarks.Flagged);
        _server["INBOX"].Messages.Remove(gone);
        _server["INBOX"].Add("New");
        var report = await sync.ExecuteAsync(_account.Id, null, Ct);

        Assert.Equal([$"FLAGS 1:* CHANGEDSINCE {known}"], FlagReads());
        Assert.Equal(1, report.NewMessages);
        var messages = await Queries().GetMessagesAsync((await InboxAsync()).Id, 0, 50, Ct);
        Assert.Equal(["New", "Other", "Keep"], messages.Select(m => m.Subject));
        Assert.True(messages.Single(m => m.Subject == "Keep").IsFlagged);
        Assert.False(messages.Single(m => m.Subject == "Keep").IsUnread);
        Assert.False(messages.Single(m => m.Subject == "Other").IsUnread);

        // Nothing changed since: the UIDs are still listed (an expunge moves no sequence), no flag is read.
        _server.Commands.Clear();
        await sync.ExecuteAsync(_account.Id, null, Ct);
        Assert.Empty(FlagReads());
    }

    [Fact]
    public async Task The_whole_window_is_read_again_periodically_after_a_restart_and_without_condstore()
    {
        _server.CondStore = true;
        var uid = _server["INBOX"].Add("Mail");
        var sync = Sync();
        await sync.ExecuteAsync(_account.Id, null, Ct);
        FlagReads();

        var reads = new List<string>();
        for (var pass = 0; pass <= SynchronizeAccount.IncrementalPassesBetweenFullReads + 1; pass++)
        {
            _server["INBOX"].SetFlags(uid, pass % 2 == 0 ? MessageMarks.Seen : MessageMarks.None);
            await sync.ExecuteAsync(_account.Id, null, Ct);
            reads.AddRange(FlagReads());
        }

        Assert.Equal(2, reads.Count(r => r == "FLAGS 1:*"));
        Assert.Equal(SynchronizeAccount.IncrementalPassesBetweenFullReads, reads.Count(r => r.Contains("CHANGEDSINCE", StringComparison.Ordinal)));
        Assert.Equal(["FLAGS 1:*", "FLAGS 1:*"], [reads[0], reads[SynchronizeAccount.IncrementalPassesBetweenFullReads + 1]]);

        // A new process never trusts the saved sequence before one whole read.
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        Assert.Equal(["FLAGS 1:*"], FlagReads());

        _server.CondStore = false;
        await sync.ExecuteAsync(_account.Id, null, Ct);
        await sync.ExecuteAsync(_account.Id, null, Ct);
        Assert.Equal(["FLAGS 1:*", "FLAGS 1:*"], FlagReads());
    }

    [Fact]
    public async Task A_message_left_as_changed_locally_is_read_again_by_the_next_condstore_pass()
    {
        _server.CondStore = true;
        var uid = _server["INBOX"].Add("Mail");
        var sync = Sync();
        await sync.ExecuteAsync(_account.Id, null, Ct);
        await sync.ExecuteAsync(_account.Id, null, Ct);
        var inbox = await InboxAsync();

        // Another client reads and flags the message while this one marks it read: its change will not move the sequence.
        _server["INBOX"].SetFlags(uid, MessageMarks.Seen | MessageMarks.Flagged);
        var operation = await _db.Operations.EnqueueAsync(
            new PendingOperation(0, _account.Id, OperationKind.SetFlags, "INBOX", _server["INBOX"].UidValidity, [uid], MessageMarks.Seen, MessageMarks.None, null, null, 0),
            Ct);
        await sync.SyncFolderNowAsync(_account.Id, inbox.Id, null, Ct);
        Assert.False((await Queries().GetMessagesAsync(inbox.Id, 0, 50, Ct)).Single().IsFlagged);

        await _db.Operations.CompleteAsync(operation, Ct);
        await sync.SyncFolderNowAsync(_account.Id, inbox.Id, null, Ct);

        var message = (await Queries().GetMessagesAsync(inbox.Id, 0, 50, Ct)).Single();
        Assert.True(message.IsFlagged);
        Assert.False(message.IsUnread);
        Assert.Contains(FlagReads(), r => r.Contains("CHANGEDSINCE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sync_is_idempotent_when_repeated()
    {
        _server["INBOX"].Add("Once");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        Assert.Single(await Queries().GetMessagesAsync((await InboxAsync()).Id, 0, 50, Ct));
    }

    [Fact]
    public async Task Uidvalidity_change_rebuilds_the_folder_cache()
    {
        _server["INBOX"].Add("A");
        _server["INBOX"].Add("B");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        var before = await Queries().GetMessagesAsync((await InboxAsync()).Id, 0, 50, Ct);

        _server["INBOX"].Reset(newValidity: 2000);
        await Sync().ExecuteAsync(_account.Id, null, Ct);

        var after = await Queries().GetMessagesAsync((await InboxAsync()).Id, 0, 50, Ct);
        Assert.Equal(2, after.Count);
        Assert.All(after, m => Assert.Equal(2000u, m.UidValidity));
        Assert.Empty(after.Select(m => m.Key).Intersect(before.Select(m => m.Key)));
    }

    [Fact]
    public async Task Folders_removed_on_the_server_lose_their_cache()
    {
        _server["Clients"].Add("Client mail");
        await Sync().ExecuteAsync(_account.Id, (await SyncAndGet("Clients")).Id, Ct);
        _server.RemoveFolder("Clients");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        Assert.DoesNotContain(await _db.Mail.GetFoldersAsync(_account.Id, Ct), f => f.Path == "Clients");
    }

    [Fact]
    public async Task Content_is_downloaded_once_then_served_from_cache()
    {
        _server["INBOX"].Add("Hello", body: "Line one\nLine two");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        var message = (await Queries().GetMessagesAsync((await InboxAsync()).Id, 0, 1, Ct)).Single();

        var first = await Queries().GetContentAsync(_account.Id, message.Key, Ct);
        var second = await Queries().GetContentAsync(_account.Id, message.Key, Ct);

        Assert.Equal(ContentStatus.Loaded, first.Status);
        Assert.Equal("Line one\nLine two", second.Content!.PlainText);
        Assert.Single(_server.Commands, c => c.StartsWith("BODY", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Newest_inbox_messages_are_downloaded_ahead_within_the_settings()
    {
        var options = new PrefetchOptions(Count: 20, MaxSize: 64 * 1024, Parallelism: 2);
        for (var i = 0; i < options.Count + 5; i++)
        {
            _server["INBOX"].Add($"Message {i}", body: $"Body {i}");
        }

        var big = _server["INBOX"].Add("Huge", body: new string('x', (int)options.MaxSize + 1));
        var queries = Queries();
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        var opened = _server.SessionsOpened;

        // The newest 20 include the huge one, left for when it is opened: 19 downloaded.
        Assert.Equal(options.Count - 1, await queries.PrefetchInboxAsync(_account.Id, options, Ct));
        Assert.Equal(options.Count - 1, _server.Commands.Count(c => c.StartsWith("BODY", StringComparison.Ordinal)));
        Assert.DoesNotContain($"BODY {big}", _server.Commands);
        Assert.True(_server.SessionsOpened - opened <= options.Parallelism);

        // Only the newest messages, never further back in the history: another pass downloads nothing,
        // until new mail arrives (then only the new one).
        Assert.Equal(0, await queries.PrefetchInboxAsync(_account.Id, options, Ct));
        _server["INBOX"].Add("Fresh", date: DateTimeOffset.UtcNow.AddDays(1), body: "Fresh body");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        Assert.Equal(1, await queries.PrefetchInboxAsync(_account.Id, options, Ct));
        Assert.Equal(options.Count, _server.Commands.Count(c => c.StartsWith("BODY", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Messages_downloaded_ahead_run_as_many_at_a_time_as_set_leaving_a_connection_free(int parallelism)
    {
        for (var i = 0; i < 12; i++)
        {
            _server["INBOX"].Add($"Message {i}", body: $"Body {i}");
        }

        var queries = Queries();
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        var opened = _server.SessionsOpened;
        _server.BodyDelay = TimeSpan.FromMilliseconds(300);

        Assert.Equal(12, await queries.PrefetchInboxAsync(_account.Id, PrefetchOptions.Default with { Parallelism = parallelism }, Ct));
        Assert.Equal(parallelism, _server.MaxConcurrentDownloads);
        Assert.True(parallelism < MailAccess.MaxIdleSessions);
        Assert.True(_server.SessionsOpened - opened <= parallelism);
    }

    [Fact]
    public async Task A_message_that_fails_does_not_stop_the_others_downloaded_ahead()
    {
        for (var i = 0; i < 6; i++)
        {
            _server["INBOX"].Add($"Message {i}", body: $"Body {i}");
        }

        var queries = Queries();
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        _server.BrokenContentUid = 3;

        Assert.Equal(5, await queries.PrefetchInboxAsync(_account.Id, PrefetchOptions.Default, Ct));
        Assert.Equal(6, _server.Commands.Count(c => c.StartsWith("BODY", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_first_synchronization_lists_only_the_window_set_by_the_user()
    {
        for (var i = 0; i < 260; i++)
        {
            _server["INBOX"].Add($"Message {i}", body: $"Body {i}");
        }

        var sync = Sync();
        sync.InitialWindowSize = 200;
        await sync.ExecuteAsync(_account.Id, null, Ct);

        Assert.Equal(200, (await _db.Mail.GetSyncStateAsync((await InboxAsync()).Id, Ct)).CachedCount);
        sync.InitialWindowSize = 5;
        Assert.Equal(Shirmail.Application.Preferences.UserPreferences.MinSyncWindow, sync.InitialWindowSize);
    }

    [Fact]
    public async Task Missing_password_is_reported_without_opening_a_session()
    {
        var report = await Sync(password: null).ExecuteAsync(_account.Id, null, Ct);
        Assert.Equal(SyncStatus.MissingPassword, report.Status);
        Assert.Equal(0, _server.SessionsOpened);
    }

    [Fact]
    public async Task Deleting_an_account_cascades_to_its_cache()
    {
        _server["INBOX"].Add("To be purged");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        await _db.Accounts.DeleteAsync(_account.Id, Ct);

        await using var connection = await _db.Database.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT COUNT(*) FROM folders) + (SELECT COUNT(*) FROM messages);";
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task Database_from_a_newer_version_is_refused()
    {
        await using (var connection = await _db.Database.OpenAsync(Ct))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA user_version = 999;";
            await command.ExecuteNonQueryAsync(Ct);
        }

        SqliteConnection.ClearAllPools();
        var reopened = new SqliteDatabase(_db.Path, NullLogger<SqliteDatabase>.Instance);
        await Assert.ThrowsAsync<LocalDatabaseTooNewException>(() => reopened.OpenAsync(Ct));
    }

    private async Task<MailFolder> SyncAndGet(string path)
    {
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        return (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Path == path);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Message actions against the real SQLite cache and a scripted IMAP server, online and offline.</summary>
public sealed class MessageActionsTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private Account _account = null!;
    private MailAccess _access = null!;
    private OperationProcessor _processor = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server.AddFolder("Trash", SpecialFolder.Trash);
        _server.AddFolder("Archive", SpecialFolder.Archive);
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        _access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        _processor = new OperationProcessor(_access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private SynchronizeAccount Sync() => new(_access, _db.Mail, _processor, NullLogger<SynchronizeAccount>.Instance);

    private MessageActions Actions() => new(_db.Mail, _db.Operations, _processor);

    /// <summary>Actions return before the server is reached: waits for the background send.</summary>
    private Task SentAsync() => _processor.WhenIdleAsync(_account.Id);

    private async Task<MailFolder> FolderAsync(SpecialFolder role) => (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == role);

    private async Task<IReadOnlyList<MessageSummary>> MessagesAsync(SpecialFolder role) => await _db.Mail.GetMessagesAsync((await FolderAsync(role)).Id, 0, 100, false, Ct);

    private async Task<MessageSummary> SeedAsync(string subject = "Hello")
    {
        _server["INBOX"].Add(subject);
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        return (await MessagesAsync(SpecialFolder.Inbox)).Single(m => m.Subject == subject);
    }

    [Fact]
    public async Task Marking_read_updates_cache_counter_and_server()
    {
        var message = await SeedAsync();
        Assert.Equal(1, (await FolderAsync(SpecialFolder.Inbox)).UnreadCount);

        var result = await Actions().MarkReadAsync(_account.Id, [message.Key], read: true, Ct);

        Assert.Equal(ActionStatus.Applied, result.Status);
        Assert.False((await MessagesAsync(SpecialFolder.Inbox)).Single().IsUnread);
        Assert.Equal(0, (await FolderAsync(SpecialFolder.Inbox)).UnreadCount);
        await SentAsync();
        Assert.True(_server["INBOX"].Messages[message.Uid].Message.Flags.HasFlag(MessageMarks.Seen));
        Assert.Equal(0, await _db.Operations.CountPendingAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Offline_changes_are_kept_locally_and_replayed_before_the_next_sync()
    {
        var message = await SeedAsync();
        _server.Offline = true;

        var result = await Actions().SetFlaggedAsync(_account.Id, [message.Key], flagged: true, Ct);
        await SentAsync();

        Assert.Equal(ActionStatus.Applied, result.Status);
        Assert.True((await MessagesAsync(SpecialFolder.Inbox)).Single().IsFlagged);
        Assert.Equal(1, await _db.Operations.CountPendingAsync(_account.Id, Ct));
        Assert.False(_server["INBOX"].Messages[message.Uid].Message.Flags.HasFlag(MessageMarks.Flagged));

        _server.Offline = false;
        await Sync().ExecuteAsync(_account.Id, null, Ct);

        Assert.True(_server["INBOX"].Messages[message.Uid].Message.Flags.HasFlag(MessageMarks.Flagged));
        Assert.True((await MessagesAsync(SpecialFolder.Inbox)).Single().IsFlagged); // not reverted by the sync
        Assert.Equal(0, await _db.Operations.CountPendingAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Marking_a_folder_read_offline_never_marks_mail_that_arrived_afterwards()
    {
        await SeedAsync("First");
        await SeedAsync("Second");
        _server.Offline = true;

        var result = await Actions().MarkFolderReadAsync(_account.Id, (await FolderAsync(SpecialFolder.Inbox)).Id, Ct);
        await SentAsync();

        Assert.Equal(ActionStatus.Applied, result.Status);
        Assert.Equal(1, await _db.Operations.CountPendingAsync(_account.Id, Ct));
        Assert.All(await MessagesAsync(SpecialFolder.Inbox), m => Assert.False(m.IsUnread));
        Assert.Equal(0, (await FolderAsync(SpecialFolder.Inbox)).UnreadCount);

        // New mail comes in while offline, then the connection is back.
        var late = _server["INBOX"].Add("Arrived later");
        _server.Offline = false;
        await Sync().ExecuteAsync(_account.Id, null, Ct);

        var inbox = _server["INBOX"].Messages;
        Assert.All(inbox.Where(m => m.Key != late), m => Assert.True(m.Value.Message.Flags.HasFlag(MessageMarks.Seen)));
        Assert.False(inbox[late].Message.Flags.HasFlag(MessageMarks.Seen));
        Assert.True((await MessagesAsync(SpecialFolder.Inbox)).Single(m => m.Uid == late).IsUnread);
        Assert.Equal(0, await _db.Operations.CountPendingAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Marking_read_a_folder_never_downloaded_changes_nothing_until_it_is()
    {
        _server["Clients"].Add("Never seen here");
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        var clients = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Path == "Clients");
        Assert.Equal(1, clients.UnreadCount);

        Assert.Equal(ActionStatus.FolderNotDownloaded, (await Actions().MarkFolderReadAsync(_account.Id, clients.Id, Ct)).Status);
        Assert.Equal(1, (await _db.Mail.GetFolderAsync(clients.Id, Ct))!.UnreadCount);

        await Sync().SyncFolderNowAsync(_account.Id, clients.Id, null, Ct);
        Assert.Equal(ActionStatus.Applied, (await Actions().MarkFolderReadAsync(_account.Id, clients.Id, Ct)).Status);
        await SentAsync();
        Assert.Equal(0, (await _db.Mail.GetFolderAsync(clients.Id, Ct))!.UnreadCount);
        Assert.All(_server["Clients"].Messages.Values, m => Assert.True(m.Message.Flags.HasFlag(MessageMarks.Seen)));
    }

    [Fact]
    public async Task Marking_a_folder_with_nothing_unread_sends_nothing()
    {
        var message = await SeedAsync();
        await Actions().MarkReadAsync(_account.Id, [message.Key], read: true, Ct);
        await SentAsync();
        var commands = _server.Commands.Count;

        var result = await Actions().MarkFolderReadAsync(_account.Id, (await FolderAsync(SpecialFolder.Inbox)).Id, Ct);
        await SentAsync();

        Assert.Equal(ActionStatus.NothingToDo, result.Status);
        Assert.Equal(commands, _server.Commands.Count);
    }

    [Fact]
    public async Task Moving_removes_locally_and_the_message_appears_in_the_target_after_its_sync()
    {
        var message = await SeedAsync();
        var clients = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Path == "Clients");

        var result = await Actions().MoveAsync(_account.Id, [message.Key], clients.Id, Ct);

        Assert.Equal(ActionStatus.Applied, result.Status);
        Assert.Empty(await MessagesAsync(SpecialFolder.Inbox));
        await SentAsync();
        Assert.Empty(_server["INBOX"].Messages);
        await Sync().ExecuteAsync(_account.Id, clients.Id, Ct);
        Assert.Equal("Hello", (await _db.Mail.GetMessagesAsync(clients.Id, 0, 10, false, Ct)).Single().Subject);
    }

    [Fact]
    public async Task Archive_uses_the_archive_folder_and_reports_when_missing()
    {
        var message = await SeedAsync();
        Assert.Equal(ActionStatus.Applied, (await Actions().ArchiveAsync(_account.Id, [message.Key], Ct)).Status);
        await SentAsync();
        Assert.Single(_server["Archive"].Messages);

        var other = await SeedAsync("Second");
        Assert.Equal(ActionStatus.TargetFolderMissing, (await Actions().MarkSpamAsync(_account.Id, [other.Key], Ct)).Status);
        Assert.Single(await MessagesAsync(SpecialFolder.Inbox)); // nothing removed
    }

    [Fact]
    public async Task Delete_moves_to_trash_and_permanent_deletion_requires_confirmation()
    {
        var message = await SeedAsync();
        Assert.False(await Actions().IsPermanentDeleteAsync(_account.Id, [message.Key], Ct));
        await Actions().DeleteAsync(_account.Id, [message.Key], permanentConfirmed: false, Ct);
        await SentAsync();
        Assert.Single(_server["Trash"].Messages);

        var trash = await FolderAsync(SpecialFolder.Trash);
        await Sync().ExecuteAsync(_account.Id, trash.Id, Ct);
        var inTrash = (await _db.Mail.GetMessagesAsync(trash.Id, 0, 10, false, Ct)).Single();
        Assert.True(await Actions().IsPermanentDeleteAsync(_account.Id, [inTrash.Key], Ct));

        var refused = await Actions().DeleteAsync(_account.Id, [inTrash.Key], permanentConfirmed: false, Ct);
        Assert.Equal(ActionStatus.ConfirmationRequired, refused.Status);
        Assert.Single(_server["Trash"].Messages);

        var confirmed = await Actions().DeleteAsync(_account.Id, [inTrash.Key], permanentConfirmed: true, Ct);
        Assert.Equal(ActionStatus.Applied, confirmed.Status);
        Assert.Empty(await _db.Mail.GetMessagesAsync(trash.Id, 0, 10, false, Ct)); // gone at once, before the server
        await SentAsync();
        Assert.Empty(_server["Trash"].Messages);
    }

    [Fact]
    public async Task A_mixed_selection_moves_to_trash_and_deletes_permanently_only_what_was_in_the_trash()
    {
        var first = await SeedAsync();
        await Actions().DeleteAsync(_account.Id, [first.Key], permanentConfirmed: false, Ct);
        await SentAsync();
        var trash = await FolderAsync(SpecialFolder.Trash);
        await Sync().ExecuteAsync(_account.Id, trash.Id, Ct);
        var inTrash = (await _db.Mail.GetMessagesAsync(trash.Id, 0, 10, false, Ct)).Single();
        var inInbox = await SeedAsync("Second");

        Assert.True(await Actions().IsPermanentDeleteAsync(_account.Id, [inTrash.Key, inInbox.Key], Ct));
        var refused = await Actions().DeleteAsync(_account.Id, [inTrash.Key, inInbox.Key], permanentConfirmed: false, Ct);
        Assert.Equal(ActionStatus.ConfirmationRequired, refused.Status);
        Assert.Single(await MessagesAsync(SpecialFolder.Inbox)); // nothing done before the confirmation

        var confirmed = await Actions().DeleteAsync(_account.Id, [inTrash.Key, inInbox.Key], permanentConfirmed: true, Ct);
        await SentAsync();

        Assert.Equal(ActionStatus.Applied, confirmed.Status);
        Assert.Empty(_server["INBOX"].Messages);
        Assert.Equal("Second", Assert.Single(_server["Trash"].Messages).Value.Message.Subject);
    }

    [Fact]
    public async Task A_folder_of_another_account_is_never_a_target()
    {
        var message = await SeedAsync();
        var clients = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Path == "Clients");

        var result = await Actions().MoveAsync(AccountId.New(), [message.Key], clients.Id, Ct);

        Assert.Equal(ActionStatus.TargetFolderMissing, result.Status);
        Assert.Single(await MessagesAsync(SpecialFolder.Inbox));
    }

    [Fact]
    public async Task Queued_operation_is_dropped_when_the_mailbox_was_rebuilt()
    {
        var message = await SeedAsync();
        _server.Offline = true;
        await Actions().SetFlaggedAsync(_account.Id, [message.Key], flagged: true, Ct);
        await SentAsync();

        _server["INBOX"].Add("Unrelated");
        _server["INBOX"].Reset(newValidity: 4242); // UIDs now mean different messages
        _server.Offline = false;
        await Sync().ExecuteAsync(_account.Id, null, Ct);

        Assert.All(_server["INBOX"].Messages.Values, m => Assert.False(m.Message.Flags.HasFlag(MessageMarks.Flagged)));
        Assert.Equal(0, await _db.Operations.CountPendingAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task Actions_are_applied_locally_at_once_while_the_server_is_slow()
    {
        var message = await SeedAsync();
        var other = await SeedAsync("Second");
        _server.WriteDelay = TimeSpan.FromSeconds(2);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        await Actions().MarkReadAsync(_account.Id, [other.Key], read: true, Ct);
        await Actions().ArchiveAsync(_account.Id, [message.Key], Ct);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"the actions waited for the server ({clock.Elapsed})");
        var inbox = await MessagesAsync(SpecialFolder.Inbox);
        Assert.False(Assert.Single(inbox).IsUnread);
        Assert.Empty(_server["Archive"].Messages);

        await SentAsync();
        Assert.Single(_server["Archive"].Messages);
        Assert.True(_server["INBOX"].Messages[other.Uid].Message.Flags.HasFlag(MessageMarks.Seen));
        Assert.Equal(0, await _db.Operations.CountPendingAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task A_change_the_server_refuses_twice_is_undone_from_the_server_state()
    {
        var moved = await SeedAsync();
        var read = await SeedAsync("Second");
        var replies = new List<ServerReply>();
        _processor.ServerReplied += (_, reply) =>
        {
            lock (replies)
            {
                replies.Add(reply);
            }
        };
        _server.RefuseWrites = true;
        var gate = _server.WriteGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await Actions().MarkReadAsync(_account.Id, [read.Key], read: true, Ct);
        await Actions().ArchiveAsync(_account.Id, [moved.Key], Ct);
        Assert.Single(await MessagesAsync(SpecialFolder.Inbox)); // archived at once, before the server has answered
        gate.SetResult();
        await SentAsync();

        // Both are back as the server holds them: the archived message in INBOX, the other one unread.
        var inbox = await MessagesAsync(SpecialFolder.Inbox);
        Assert.Equal(["Hello", "Second"], inbox.Select(m => m.Subject).Order());
        Assert.True(inbox.Single(m => m.Subject == "Second").IsUnread);
        Assert.Equal(2, (await FolderAsync(SpecialFolder.Inbox)).UnreadCount);
        Assert.Equal(0, await _db.Operations.CountPendingAsync(_account.Id, Ct));
        Assert.Equal(2, replies.Sum(r => r.Rejected));
        Assert.Equal(4, _server.Commands.Count(c => c == "REFUSED")); // each tried twice

        // Not tried again later.
        _server.RefuseWrites = false;
        await Sync().ExecuteAsync(_account.Id, null, Ct);
        Assert.Empty(_server["Archive"].Messages);
    }

    [Fact]
    public async Task A_synchronization_leaves_messages_whose_change_still_waits_as_they_are()
    {
        var read = await SeedAsync();
        var moved = await SeedAsync("Second");
        var gone = await SeedAsync("Third");
        await _db.Mail.SetFlagsLocallyAsync([read.Key], MessageMarks.Seen, MessageMarks.None, Ct);
        await _db.Mail.RemoveLocallyAsync([moved.Key], Ct);
        _server["INBOX"].Messages.Remove(gone.Uid);

        // The server still has the old state of the first two: they wait in the queue, the cache keeps them.
        var inbox = await FolderAsync(SpecialFolder.Inbox);
        var flags = _server["INBOX"].Messages.ToDictionary(m => m.Key, m => m.Value.Message.Flags);
        var status = new FolderStatus(_server["INBOX"].UidValidity, _server["INBOX"].NextUid, flags.Count, flags.Count, 0);
        await _db.Mail.ApplySyncAsync(new FolderSyncBatch(inbox.Id, status, [], new KnownWindow(1, flags) { Pending = new HashSet<uint> { read.Uid, moved.Uid } }), Ct);

        var cached = await MessagesAsync(SpecialFolder.Inbox);
        Assert.False(Assert.Single(cached).IsUnread); // still read; "Third", expunged on the server, is gone
        Assert.Equal(read.Uid, cached[0].Uid);
    }

    [Fact]
    public async Task Repeating_the_same_action_is_harmless()
    {
        var message = await SeedAsync();
        await Actions().MarkReadAsync(_account.Id, [message.Key], read: true, Ct);
        var again = await Actions().MarkReadAsync(_account.Id, [message.Key], read: true, Ct);
        await SentAsync();
        Assert.Equal(ActionStatus.NothingToDo, again.Status);
        Assert.Single(_server.Commands, c => c.StartsWith("STORE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_message_read_while_a_synchronization_is_answered_stays_read_and_counted_so()
    {
        var first = await SeedAsync("First");
        await SeedAsync("Second");
        _server["INBOX"].Add("Third");
        var inbox = await FolderAsync(SpecialFolder.Inbox);
        _server.WhileAnswering = async () =>
        {
            await Actions().MarkReadAsync(_account.Id, [first.Key], read: true, Ct);
            await SentAsync();
        };

        await Sync().SyncFolderNowAsync(_account.Id, inbox.Id, null, Ct);

        // The answer says three unread: one was read since, and the new one is there.
        Assert.False((await MessagesAsync(SpecialFolder.Inbox)).Single(m => m.Subject == "First").IsUnread);
        inbox = await FolderAsync(SpecialFolder.Inbox);
        Assert.Equal((3, 2), (inbox.TotalCount, inbox.UnreadCount));

        await Sync().SyncFolderNowAsync(_account.Id, inbox.Id, null, Ct);
        inbox = await FolderAsync(SpecialFolder.Inbox);
        Assert.Equal((3, 2), (inbox.TotalCount, inbox.UnreadCount));
    }

    [Fact]
    public async Task A_folder_marked_read_while_a_synchronization_is_answered_keeps_no_unread_message()
    {
        await SeedAsync("First");
        await SeedAsync("Second");
        var inbox = await FolderAsync(SpecialFolder.Inbox);
        _server.WhileAnswering = async () =>
        {
            await Actions().MarkFolderReadAsync(_account.Id, inbox.Id, Ct);
            await SentAsync();
        };

        await Sync().SyncFolderNowAsync(_account.Id, inbox.Id, null, Ct);

        Assert.All(await MessagesAsync(SpecialFolder.Inbox), m => Assert.False(m.IsUnread));
        Assert.Equal(0, (await FolderAsync(SpecialFolder.Inbox)).UnreadCount);
    }

    [Fact]
    public async Task A_change_still_to_be_sent_is_not_undone_in_the_counters()
    {
        var first = await SeedAsync("First");
        await SeedAsync("Second");
        var inbox = await FolderAsync(SpecialFolder.Inbox);
        var gate = _server.WriteGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Actions().MarkReadAsync(_account.Id, [first.Key], read: true, Ct);

        // "Second" is read on another device meanwhile: that one is counted.
        _server["INBOX"].SetFlags(_server["INBOX"].Messages.Keys.Max(), MessageMarks.Seen);
        await Sync().SyncFolderNowAsync(_account.Id, inbox.Id, null, Ct);
        Assert.Equal(0, (await FolderAsync(SpecialFolder.Inbox)).UnreadCount);

        gate.SetResult();
        await SentAsync();
        await Sync().SyncFolderNowAsync(_account.Id, inbox.Id, null, Ct);
        Assert.Equal(0, (await FolderAsync(SpecialFolder.Inbox)).UnreadCount);
    }

    [Fact]
    public async Task The_counters_of_a_folder_not_shown_keep_what_was_read_meanwhile()
    {
        var message = await SeedAsync();
        var sent = await FolderAsync(SpecialFolder.Sent);
        _server.WhileAnswering = () => Actions().MarkReadAsync(_account.Id, [message.Key], read: true, Ct);

        // Sent is the folder shown: the counters of the Inbox are asked apart.
        await Sync().ExecuteAsync(_account.Id, sent.Id, Ct);

        Assert.Equal(0, (await FolderAsync(SpecialFolder.Inbox)).UnreadCount);
        await SentAsync();
    }
}

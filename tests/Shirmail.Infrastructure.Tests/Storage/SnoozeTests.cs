// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Snooze: hidden from its list until the time comes, then back unread (on the server too).</summary>
public sealed class SnoozeTests : IAsyncLifetime
{
    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private readonly ManualTime _time = new(DateTimeOffset.UtcNow);
    private Account _account = null!;
    private OperationProcessor _processor = null!;
    private SnoozeMessages _snooze = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        _processor = new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance);
        _snooze = new SnoozeMessages(_db.Mail, new MessageActions(_db.Mail, _db.Operations, _processor), _time, NullLogger<SnoozeMessages>.Instance);
        _server["INBOX"].Add("Later", DateTimeOffset.UtcNow.AddHours(-1), flags: MessageMarks.Seen);
        _server["INBOX"].Add("Now", DateTimeOffset.UtcNow);
        await new SynchronizeAccount(access, _db.Mail, _processor, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private async Task<(int Back, int Answered)> WakeAsync()
    {
        var woken = await _snooze.WakeAsync(Ct);
        return (woken.Back, woken.Answered);
    }

    private async Task<IReadOnlyList<string>> InboxAsync()
    {
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        return [.. (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 50, false, Ct)).Select(m => m.Subject)];
    }

    [Fact]
    public async Task A_snoozed_message_is_hidden_then_comes_back_unread()
    {
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var later = (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 50, false, Ct)).Single(m => m.Subject == "Later");
        Assert.Null(await _snooze.NextAsync(Ct));
        await _snooze.SnoozeAsync([later.Key], _time.GetUtcNow().AddHours(3), Ct);
        Assert.Equal(_time.GetUtcNow().AddHours(3), await _snooze.NextAsync(Ct));

        Assert.Equal(["Now"], await InboxAsync());
        var (message, until) = Assert.Single(await _snooze.ListAsync(_account.Id, Ct));
        Assert.Equal("Later", message.Subject);
        Assert.Equal(_time.GetUtcNow().AddHours(3), until);

        Assert.Equal(0, await _snooze.WakeDueAsync(Ct));
        _time.Advance(TimeSpan.FromHours(3));
        // Which one came back is told with it, once: a second pass finds nothing left to tell.
        var (account, keys) = Assert.Single((await _snooze.WakeAsync(Ct)).Messages);
        Assert.Equal((_account.Id, later.Key), (account, Assert.Single(keys)));
        Assert.Empty((await _snooze.WakeAsync(Ct)).Messages);
        await _processor.WhenIdleAsync(_account.Id);

        Assert.Equal(["Now", "Later"], await InboxAsync());
        Assert.False(_server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Later").Message.Flags.HasFlag(MessageMarks.Seen));
        Assert.Empty(await _snooze.ListAsync(_account.Id, Ct));
    }

    [Fact]
    public async Task A_snoozed_message_can_come_back_at_once()
    {
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        var later = (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 50, false, Ct)).Single(m => m.Subject == "Later");
        await _snooze.SnoozeAsync([later.Key], _time.GetUtcNow().AddDays(2), Ct);
        Assert.Equal(1, await _snooze.BringBackAsync(_account.Id, [later.Key], Ct));
        Assert.Equal(0, await _snooze.BringBackAsync(_account.Id, [later.Key], Ct));
        Assert.Contains("Later", await InboxAsync());
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private async Task<Domain.Mail.MessageSummary> InboxMessageAsync(string subject)
    {
        var inbox = (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Role == SpecialFolder.Inbox);
        return (await _db.Mail.GetMessagesAsync(inbox.Id, 0, 50, false, Ct)).Single(m => m.Subject == subject);
    }

    [Fact]
    public async Task A_snooze_unless_replied_with_no_reply_comes_back_unread()
    {
        var later = await InboxMessageAsync("Later");
        await _snooze.SnoozeUnlessRepliedAsync([later.Key], _time.GetUtcNow().AddHours(3), Ct);
        Assert.Equal([later.Key], await _snooze.ListUnlessRepliedAsync(_account.Id, Ct));

        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal((1, 0), await WakeAsync());
        await _processor.WhenIdleAsync(_account.Id);

        Assert.False(_server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Later").Message.Flags.HasFlag(MessageMarks.Seen));
    }

    /// <summary>A message arrives after the snooze was set and is put in the conversation of "Later".</summary>
    private async Task ArrivesAsync(Domain.Mail.MessageSummary later, string from, DateTimeOffset date)
    {
        _server["INBOX"].Add("Re: Later", date);
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance);
        await new SynchronizeAccount(access, _db.Mail, _processor, NullLogger<SynchronizeAccount>.Instance).ExecuteAsync(_account.Id, null, Ct);
        await using var connection = await _db.Database.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE messages SET thread_id = $t, from_address = $from WHERE subject = 'Re: Later';";
        command.Parameters.AddWithValue("$t", later.ThreadId);
        command.Parameters.AddWithValue("$from", from);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task A_snooze_unless_replied_is_dropped_quietly_when_someone_else_wrote_in_the_conversation()
    {
        var later = await InboxMessageAsync("Later");
        await _snooze.SnoozeUnlessRepliedAsync([later.Key], _time.GetUtcNow().AddHours(3), Ct);
        await ArrivesAsync(later, "sam@example.org", DateTimeOffset.UtcNow);

        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal((0, 1), await WakeAsync());
        await _processor.WhenIdleAsync(_account.Id);

        // Back in its list as it was: still read, on the server too.
        Assert.Contains("Later", await InboxAsync());
        Assert.Empty(await _snooze.ListAsync(_account.Id, Ct));
        Assert.True(_server["INBOX"].Messages.Values.Single(m => m.Message.Subject == "Later").Message.Flags.HasFlag(MessageMarks.Seen));
    }

    [Fact]
    public async Task A_message_of_the_account_itself_is_no_reply()
    {
        var later = await InboxMessageAsync("Later");
        await _snooze.SnoozeUnlessRepliedAsync([later.Key], _time.GetUtcNow().AddHours(3), Ct);
        await ArrivesAsync(later, _account.EmailAddress.ToUpperInvariant(), DateTimeOffset.UtcNow);

        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal((1, 0), await WakeAsync());
    }

    [Fact]
    public async Task A_message_known_before_the_snooze_or_older_than_the_snoozed_one_is_no_reply()
    {
        var later = await InboxMessageAsync("Later");
        // Older than the snoozed message, although it arrives afterwards (a folder read again).
        await _snooze.SnoozeUnlessRepliedAsync([later.Key], _time.GetUtcNow().AddHours(3), Ct);
        await ArrivesAsync(later, "sam@example.org", DateTimeOffset.UtcNow.AddDays(-2));
        await using (var connection = await _db.Database.OpenAsync(Ct))
        await using (var command = connection.CreateCommand())
        {
            // Already there when the snooze was set, in the same conversation.
            command.CommandText = "UPDATE messages SET thread_id = $t, from_address = 'sam@example.org' WHERE subject = 'Now';";
            command.Parameters.AddWithValue("$t", later.ThreadId);
            await command.ExecuteNonQueryAsync(Ct);
        }

        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal((1, 0), await WakeAsync());
    }
}

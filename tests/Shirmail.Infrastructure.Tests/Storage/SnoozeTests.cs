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
        await _snooze.SnoozeAsync([later.Key], _time.GetUtcNow().AddHours(3), Ct);

        Assert.Equal(["Now"], await InboxAsync());
        var (message, until) = Assert.Single(await _snooze.ListAsync(_account.Id, Ct));
        Assert.Equal("Later", message.Subject);
        Assert.Equal(_time.GetUtcNow().AddHours(3), until);

        Assert.Equal(0, await _snooze.WakeDueAsync(Ct));
        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal(1, await _snooze.WakeDueAsync(Ct));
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
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Out of sight, a pass reads the new mail and nothing else; everything is read again once an hour, or in sight.</summary>
public sealed class SparingSyncTests : IAsyncLifetime
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly TempDatabase _db = new();
    private readonly FakeMailbox _server = new();
    private readonly MailPace _pace = new();
    private readonly Clock _clock = new();
    private readonly InboxMarks _marks = new();
    private Account _account = null!;
    private SynchronizeAccount _sync = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var access = new MailAccess(_db.Accounts, TestCredentials.For(new StaticVault("pw")), _server, NullLogger<MailAccess>.Instance, _clock, _pace);
        _sync = new SynchronizeAccount(
            access,
            _db.Mail,
            new OperationProcessor(access, _db.Operations, _db.Mail, NullLogger<OperationProcessor>.Instance),
            NullLogger<SynchronizeAccount>.Instance,
            new AccountLocks(),
            _marks,
            _pace,
            _clock);
        _server["INBOX"].Add("First");
        _server["INBOX"].Add("Second");
        _server["Sent"].Add("Mine");
        _server["Clients"].Add("Theirs");
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private async Task<(int New, IReadOnlyList<string> Commands)> PassAsync()
    {
        _server.Commands.Clear();
        var report = await _sync.ExecuteAsync(_account.Id, null, Ct);
        Assert.True(report.Succeeded);
        return (report.NewMessages, [.. _server.Commands]);
    }

    private async Task<MailFolder> FolderAsync(string path) => (await _db.Mail.GetFoldersAsync(_account.Id, Ct)).Single(f => f.Path == path);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Out_of_sight_an_inbox_where_nothing_moved_is_only_looked_at(bool condStore)
    {
        _server.CondStore = condStore;
        await PassAsync();
        Assert.False(_sync.IsBehind(_account.Id));

        _pace.IsInSight = false;
        var (added, commands) = await PassAsync();

        Assert.Equal(0, added);
        Assert.Equal(["SELECT INBOX"], commands);
        Assert.True(_sync.IsBehind(_account.Id));
        Assert.Equal(new InboxMark(1000, 3), _marks.Read(_account.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Out_of_sight_a_new_message_is_read_and_the_other_folders_are_left_alone(bool condStore)
    {
        _server.CondStore = condStore;
        await PassAsync();
        _pace.IsInSight = false;
        await PassAsync();

        _server["INBOX"].Add("Third");
        _server["Clients"].Add("Another");
        var (added, commands) = await PassAsync();

        Assert.Equal(1, added);
        Assert.DoesNotContain("SELECT Sent", commands);
        Assert.Equal(3, (await FolderAsync("INBOX")).TotalCount);
        Assert.Equal(1, (await FolderAsync("Clients")).TotalCount);
        Assert.Equal(new InboxMark(1000, 4), _marks.Read(_account.Id));
        Assert.Single((await _db.Mail.GetArrivalsAsync(_account.Id, 0, Ct)).Keys);
    }

    [Fact]
    public async Task Out_of_sight_a_message_read_or_deleted_elsewhere_is_noticed()
    {
        await PassAsync();
        _pace.IsInSight = false;
        _server["INBOX"].SetFlags(1, MessageMarks.Seen);
        await PassAsync();
        Assert.Equal(1, (await FolderAsync("INBOX")).UnreadCount);

        _server["INBOX"].Messages.Remove(2);
        await PassAsync();
        Assert.Equal(1, (await FolderAsync("INBOX")).TotalCount);
    }

    [Fact]
    public async Task Back_in_sight_everything_is_read()
    {
        await PassAsync();
        _pace.IsInSight = false;
        await PassAsync();
        _server["Clients"].Add("Another");

        _pace.IsInSight = true;
        await PassAsync();

        Assert.Equal(2, (await FolderAsync("Clients")).TotalCount);
        Assert.False(_sync.IsBehind(_account.Id));
    }

    [Fact]
    public async Task Out_of_sight_everything_is_read_once_an_hour_and_the_first_time()
    {
        _pace.IsInSight = false;
        var (_, first) = await PassAsync();
        Assert.Contains("SELECT Sent", first);
        Assert.False(_sync.IsBehind(_account.Id));
        await PassAsync();

        _server["Clients"].Add("Another");
        _clock.Now += SynchronizeAccount.FullPassEvery;
        var (_, commands) = await PassAsync();

        Assert.Contains("SELECT Sent", commands);
        Assert.Equal(2, (await FolderAsync("Clients")).TotalCount);
        Assert.False(_sync.IsBehind(_account.Id));
    }

    [Fact]
    public async Task Out_of_sight_a_whole_pass_uses_one_connection()
    {
        _pace.IsInSight = false;

        await PassAsync();
        await PassAsync();

        Assert.Equal(1, _server.SessionsOpened);
    }
}

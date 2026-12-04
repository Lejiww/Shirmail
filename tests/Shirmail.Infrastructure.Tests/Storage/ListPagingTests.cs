// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Scrolling down a list newest first: pages read after the last row shown, through the index.</summary>
public sealed class ListPagingTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2020, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly MailboxAddress Me = new("Ada", "ada@example.org");

    private readonly TempDatabase _db = new();
    private Account _account = null!;
    private MailFolder _inbox = null!;
    private MailFolder _clients = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var folders = await _db.Mail.SaveFoldersAsync(
            _account.Id,
            [
                new RemoteFolder("INBOX", "INBOX", '/', SpecialFolder.Inbox, true),
                new RemoteFolder("Clients", "Clients", '/', SpecialFolder.None, true),
            ],
            Ct);
        _inbox = folders.Single(f => f.Role == SpecialFolder.Inbox);
        _clients = folders.Single(f => f.Path == "Clients");
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    /// <summary>
    /// <paramref name="count"/> messages, three per minute (equal dates: the key breaks ties), one in four unread, one
    /// in five answering the message before it (conversations).
    /// </summary>
    private async Task StoreAsync(MailFolder folder, int count, string prefix)
    {
        const int Batch = 2000;
        for (var first = 0; first < count; first += Batch)
        {
            var messages = Enumerable.Range(first, Math.Min(Batch, count - first)).Select(i =>
                new RemoteMessage((uint)(i + 1), $"{prefix} {i}", new MailboxAddress("Bob", "bob@example.net"), [Me], Start.AddMinutes(i / 3), "preview", i % 4 == 0 ? MessageMarks.None : MessageMarks.Seen, false, 100, $"<{prefix}-{i}@example.net>")
                {
                    InReplyTo = i % 5 == 1 ? $"<{prefix}-{i - 1}@example.net>" : null,
                    References = i % 5 == 1 ? [$"<{prefix}-{i - 1}@example.net>"] : [],
                }).ToList();
            await _db.Mail.ApplySyncAsync(new FolderSyncBatch(folder.Id, new FolderStatus(1, (uint)count + 1, count, 0, 0), messages, null), Ct);
        }
    }

    private static async Task<List<long>> WalkAsync(Func<int, MessageSummary?, Task<IReadOnlyList<MessageSummary>>> page)
    {
        var keys = new List<long>();
        MessageSummary? last = null;
        while (true)
        {
            var next = await page(keys.Count, last);
            keys.AddRange(next.Select(m => m.Key.Value));
            if (next.Count == 0)
            {
                return keys;
            }

            last = next[^1];
        }
    }

    [Fact]
    public async Task Pages_after_the_last_row_are_the_pages_by_offset()
    {
        await StoreAsync(_inbox, 1500, "inbox");
        await StoreAsync(_clients, 700, "clients");
        const int Size = 97;
        IReadOnlyList<FolderId> one = [_inbox.Id];
        IReadOnlyList<FolderId> both = [_inbox.Id, _clients.Id];

        foreach (var unreadOnly in new[] { false, true })
        {
            foreach (var folders in new[] { one, both })
            {
                var byOffset = await WalkAsync((offset, _) => _db.Mail.GetMessagesAsync(folders, offset, Size, unreadOnly, Ct));
                var byCursor = await WalkAsync((_, last) => last is null
                    ? _db.Mail.GetMessagesAsync(folders, 0, Size, unreadOnly, Ct)
                    : _db.Mail.GetMessagesAfterAsync(folders, ListCursor.After(last), Size, unreadOnly, Ct));
                Assert.NotEmpty(byOffset);
                Assert.Equal(byOffset, byCursor);

                var conversationsByOffset = await WalkAsync((offset, _) => _db.Mail.GetConversationsAsync(folders, offset, Size, unreadOnly, Ct));
                var conversationsByCursor = await WalkAsync((_, last) => last is null
                    ? _db.Mail.GetConversationsAsync(folders, 0, Size, unreadOnly, Ct)
                    : _db.Mail.GetConversationsAfterAsync(folders, ListCursor.After(last), Size, unreadOnly, Ct));
                Assert.NotEmpty(conversationsByOffset);
                Assert.True(unreadOnly || conversationsByOffset.Count < byOffset.Count, "replies are grouped");
                Assert.Equal(conversationsByOffset, conversationsByCursor);
            }
        }

        // The single-folder query gives the same rows as the list of one folder.
        Assert.Equal(
            (await _db.Mail.GetMessagesAsync(_inbox.Id, 300, 50, false, Ct)).Select(m => m.Key),
            (await _db.Mail.GetMessagesAsync(one, 300, 50, false, Ct)).Select(m => m.Key));
    }

    [Fact]
    public async Task A_page_deep_in_a_large_folder_costs_about_as_much_as_the_first()
    {
        const int Count = 20_000;
        const int Size = 100;
        await StoreAsync(_inbox, Count, "inbox");
        IReadOnlyList<FolderId> folders = [_inbox.Id];
        var deepOffset = Count - (2 * Size);
        var before = (await _db.Mail.GetMessagesAsync(folders, deepOffset - 1, 1, false, Ct)).Single();

        // Warm-up (connection pool, statement cache), then the median of a few runs of each.
        await _db.Mail.GetMessagesAsync(folders, 0, Size, false, Ct);
        await _db.Mail.GetMessagesAfterAsync(folders, ListCursor.After(before), Size, false, Ct);
        var first = await MedianAsync(() => _db.Mail.GetMessagesAsync(folders, 0, Size, false, Ct));
        var deep = await MedianAsync(() => _db.Mail.GetMessagesAfterAsync(folders, ListCursor.After(before), Size, false, Ct));
        var deepByOffset = await MedianAsync(() => _db.Mail.GetMessagesAsync(folders, deepOffset, Size, false, Ct));
        TestContext.Current.TestOutputHelper?.WriteLine($"first page {first.TotalMilliseconds:F2} ms, deep page after a row {deep.TotalMilliseconds:F2} ms, deep page by offset {deepByOffset.TotalMilliseconds:F2} ms");

        Assert.Equal(
            (await _db.Mail.GetMessagesAsync(folders, deepOffset, Size, false, Ct)).Select(m => m.Key),
            (await _db.Mail.GetMessagesAfterAsync(folders, ListCursor.After(before), Size, false, Ct)).Select(m => m.Key));

        // Same order of magnitude as the first page (a margin for a busy machine), whatever the depth.
        Assert.True(deep <= (first * 5) + TimeSpan.FromMilliseconds(20), $"deep page {deep.TotalMilliseconds:F2} ms, first page {first.TotalMilliseconds:F2} ms");
    }

    private static async Task<TimeSpan> MedianAsync(Func<Task> run)
    {
        var times = new List<TimeSpan>();
        for (var i = 0; i < 7; i++)
        {
            var clock = Stopwatch.StartNew();
            await run();
            times.Add(clock.Elapsed);
        }

        times.Sort();
        return times[times.Count / 2];
    }

    [Fact]
    public async Task The_folders_of_every_account_are_read_at_once()
    {
        var other = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(other, Ct);
        await _db.Mail.SaveFoldersAsync(other.Id, [new RemoteFolder("INBOX", "INBOX", '/', SpecialFolder.Inbox, true)], Ct);
        await _db.Mail.UpdateCountsAsync(_account.Id, new Dictionary<string, FolderCounts> { ["INBOX"] = new(12, 3) }, Ct);

        var all = await _db.Mail.GetAllFoldersAsync(Ct);

        Assert.Equal(await _db.Mail.GetFoldersAsync(_account.Id, Ct), all.Where(f => f.AccountId == _account.Id));
        Assert.Equal(await _db.Mail.GetFoldersAsync(other.Id, Ct), all.Where(f => f.AccountId == other.Id));
        Assert.Equal(3, all.Single(f => f.AccountId == _account.Id && f.Role == SpecialFolder.Inbox).UnreadCount);
    }
}

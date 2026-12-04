// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>Messages are grouped into conversations when they are stored.</summary>
public sealed class ConversationStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly MailboxAddress Me = new("Ada", "ada@example.org");
    private static readonly MailboxAddress Bob = new("Bob", "bob@example.net");
    private static readonly MailboxAddress Carol = new("Carol", "carol@example.net");

    private readonly TempDatabase _db = new();
    private Account _account = null!;
    private MailFolder _inbox = null!;
    private MailFolder _sent = null!;
    private MailFolder _all = null!;
    private MailFolder _trash = null!;
    private uint _uid;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _account = TempDatabase.NewAccount();
        await _db.Accounts.AddAsync(_account, Ct);
        var folders = await _db.Mail.SaveFoldersAsync(
            _account.Id,
            [
                new RemoteFolder("INBOX", "INBOX", '/', SpecialFolder.Inbox, true),
                new RemoteFolder("Sent", "Sent", '/', SpecialFolder.Sent, true),
                new RemoteFolder("All", "All", '/', SpecialFolder.All, true),
                new RemoteFolder("Trash", "Trash", '/', SpecialFolder.Trash, true),
            ],
            Ct);
        _inbox = folders.Single(f => f.Role == SpecialFolder.Inbox);
        _sent = folders.Single(f => f.Role == SpecialFolder.Sent);
        _all = folders.Single(f => f.Role == SpecialFolder.All);
        _trash = folders.Single(f => f.Role == SpecialFolder.Trash);
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private RemoteMessage Message(string subject, MailboxAddress from, MailboxAddress to, int hours, string id, string? inReplyTo = null, string[]? references = null, bool seen = true) =>
        new(++_uid, subject, from, [to], Start.AddHours(hours), "preview " + subject, seen ? MessageMarks.Seen : MessageMarks.None, false, 100, "<" + id + ">")
        {
            InReplyTo = inReplyTo is null ? null : "<" + inReplyTo + ">",
            References = references?.Select(r => "<" + r + ">").ToList() ?? [],
        };

    private Task StoreAsync(MailFolder folder, params RemoteMessage[] messages) =>
        _db.Mail.ApplySyncAsync(new FolderSyncBatch(folder.Id, new FolderStatus(1, _uid + 1, messages.Length, 0, 0), messages, null), Ct);

    private async Task<IReadOnlyList<MessageSummary>> ConversationsAsync(params MailFolder[] folders) =>
        await _db.Mail.GetConversationsAsync([.. folders.Select(f => f.Id)], 0, 100, false, Ct);

    [Fact]
    public async Task The_unread_filter_keeps_unread_messages_and_conversations_with_an_unread_message()
    {
        await StoreAsync(_inbox,
            Message("Devis", Bob, Me, 0, "a", seen: false),
            Message("Re: Devis", Bob, Me, 3, "c", "a", ["a"]),
            Message("Lu", Carol, Me, 2, "z"),
            Message("Nouveau", Carol, Me, 1, "y", seen: false));

        var messages = await _db.Mail.GetMessagesAsync(_inbox.Id, 0, 100, true, Ct);
        Assert.Equal(["Nouveau", "Devis"], messages.Select(m => m.Subject));
        Assert.Equal(["Nouveau", "Devis"], (await _db.Mail.GetMessagesAsync([_inbox.Id], 0, 100, true, Ct)).Select(m => m.Subject));

        // A conversation whose newest message is read stays listed while an older one is unread.
        var conversations = await _db.Mail.GetConversationsAsync([_inbox.Id], 0, 100, true, Ct);
        Assert.Equal(["Re: Devis", "Nouveau"], conversations.Select(c => c.Subject));
        Assert.Equal(3, (await ConversationsAsync(_inbox)).Count);
    }

    [Fact]
    public async Task Replies_join_their_conversation_through_their_headers_whatever_the_order()
    {
        // The second reply arrives before the message it answers.
        await StoreAsync(_inbox, Message("Re: Devis", Bob, Me, 3, "c", "b", ["a", "b"], seen: false));
        await StoreAsync(_inbox, Message("Devis", Bob, Me, 0, "a"));
        await StoreAsync(_sent, Message("Re: Devis", Me, Bob, 1, "b", "a", ["a"]));
        await StoreAsync(_inbox, Message("Autre sujet", Carol, Me, 2, "z"));

        var inbox = await ConversationsAsync(_inbox);

        Assert.Equal(["Re: Devis", "Autre sujet"], inbox.Select(c => c.Subject));
        var devis = inbox[0].Conversation!;
        Assert.Equal(3, devis.Count);
        Assert.Equal(2, devis.FolderKeys.Count);
        Assert.Equal(1, devis.UnreadCount);
        Assert.Equal(1, inbox[1].Conversation!.Count);

        var thread = await _db.Mail.GetConversationAsync(_account.Id, devis.ThreadId, Ct);
        Assert.Equal(["Devis", "Re: Devis", "Re: Devis"], thread.Select(m => m.Subject));
        Assert.Equal([Bob.Address, Me.Address, Bob.Address], thread.Select(m => m.From!.Address));
    }

    [Fact]
    public async Task Copies_in_several_folders_count_once_and_trash_is_left_out()
    {
        await StoreAsync(_inbox, Message("Planning", Bob, Me, 0, "p1"));
        await StoreAsync(_all, Message("Planning", Bob, Me, 0, "p1"));
        await StoreAsync(_inbox, Message("Re: Planning", Bob, Me, 2, "p2", "p1", ["p1"]));
        await StoreAsync(_trash, Message("Re: Planning", Bob, Me, 3, "p3", "p2", ["p1", "p2"]));

        var conversation = Assert.Single(await ConversationsAsync(_inbox)).Conversation!;

        Assert.Equal(2, conversation.Count);
        var thread = await _db.Mail.GetConversationAsync(_account.Id, conversation.ThreadId, Ct);
        Assert.Equal(2, thread.Count);
        Assert.All(thread, m => Assert.NotEqual(_all.Id, m.FolderId));
    }

    [Fact]
    public async Task A_reply_without_headers_joins_by_subject_only_with_a_shared_correspondent()
    {
        await StoreAsync(_inbox, Message("Facture octobre", Bob, Me, 0, "f1"));
        await StoreAsync(_inbox, Message("RE : Facture  Octobre", Bob, Me, 5, "f2"));
        await StoreAsync(_inbox, Message("Re: Facture octobre", Carol, Me, 6, "f3"));
        await StoreAsync(_inbox, Message("Re: Facture octobre", Bob, Me, 24 * 90, "f4"));

        var conversations = await ConversationsAsync(_inbox);

        Assert.Equal([1, 1, 2], conversations.Select(c => c.Conversation!.Count).OrderBy(c => c));
    }

    [Fact]
    public async Task Separate_conversations_merge_when_the_missing_link_arrives()
    {
        await StoreAsync(_inbox, Message("Projet", Bob, Me, 0, "x1"));
        await StoreAsync(_inbox, Message("Re: Projet (suite)", Carol, Me, 4, "x3", "x2"));
        Assert.Equal(2, (await ConversationsAsync(_inbox)).Count);

        await StoreAsync(_sent, Message("Re: Projet", Me, Bob, 2, "x2", "x1", ["x1"]));

        var merged = Assert.Single(await ConversationsAsync(_inbox, _sent));
        Assert.Equal(3, merged.Conversation!.Count);
    }

    [Fact]
    public async Task Messages_cached_before_conversations_are_threaded_from_their_headers_read_again()
    {
        await StoreAsync(_inbox, Message("Devis", Bob, Me, 0, "a"), Message("Re: Devis", Bob, Me, 2, "c", "b", ["a", "b"]));
        // Simulates a cache from before migration 13.
        await using (var connection = await _db.Database.OpenAsync(Ct))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE messages SET threaded = 0, thread_id = id, in_reply_to = NULL, references_text = NULL;";
            await command.ExecuteNonQueryAsync(Ct);
        }

        Assert.Equal(2, (await ConversationsAsync(_inbox)).Count);
        var pending = await _db.Mail.GetUnthreadedUidsAsync(_inbox.Id, 500, Ct);
        Assert.Equal(2, pending.Count);

        await _db.Mail.ApplyThreadingAsync(
            _inbox.Id,
            [
                new RemoteMessage(1, "Devis", Bob, [Me], Start, "p", MessageMarks.Seen, false, 1, "<a>"),
                new RemoteMessage(2, "Re: Devis", Bob, [Me], Start.AddHours(2), "p", MessageMarks.Seen, false, 1, "<c>") { InReplyTo = "<b>", References = ["<a>", "<b>"] },
            ],
            Ct);

        Assert.Single(await ConversationsAsync(_inbox));
        Assert.Empty(await _db.Mail.GetUnthreadedUidsAsync(_inbox.Id, 500, Ct));
    }

    [Theory]
    [InlineData("Re: Devis", "devis")]
    [InlineData("RE : TR: Fwd: Devis  site", "devis site")]
    [InlineData("Re[2]: Devis", "devis")]
    [InlineData("AW: Angebot", "angebot")]
    [InlineData("Réunion: lundi", "réunion: lundi")]
    [InlineData("", "")]
    public void Subjects_lose_their_reply_prefixes(string subject, string expected)
    {
        Assert.Equal(expected, ConversationRules.NormalizeSubject(subject));
    }
}

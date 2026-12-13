// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Storage;

/// <summary>
/// Conversations: messages are grouped when they are stored, from their Message-ID, In-Reply-To and
/// References headers; a reply found only by its "Re:" subject joins a conversation when it shares a
/// correspondent (other than the account itself) and is less than 60 days apart. Conversations that
/// turn out to be one (a missing message arrives later) are merged.
/// </summary>
public sealed partial class SqliteMailStore
{
    /// <summary>Folders whose messages are not counted in a conversation.</summary>
    private static readonly string ConversationExcludedRoles = string.Join(", ", new[] { SpecialFolder.Junk, SpecialFolder.Trash }.Select(r => ((int)r).ToString(CultureInfo.InvariantCulture)));

    public Task<IReadOnlyList<MessageSummary>> GetConversationsAsync(IReadOnlyList<FolderId> folderIds, int offset, int limit, bool unreadOnly, CancellationToken cancellationToken) =>
        ReadConversationsAsync(folderIds, offset, null, limit, unreadOnly, cancellationToken);

    public Task<IReadOnlyList<MessageSummary>> GetConversationsAfterAsync(IReadOnlyList<FolderId> folderIds, ListCursor after, int limit, bool unreadOnly, CancellationToken cancellationToken) =>
        ReadConversationsAsync(folderIds, 0, after, limit, unreadOnly, cancellationToken);

    /// <summary>A page of conversations, newest first: after <paramref name="offset"/> of them, or after the conversation whose newest message is <paramref name="after"/>.</summary>
    private Task<IReadOnlyList<MessageSummary>> ReadConversationsAsync(IReadOnlyList<FolderId> folderIds, int offset, ListCursor? after, int limit, bool unreadOnly, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        if (folderIds.Count == 0)
        {
            return (IReadOnlyList<MessageSummary>)[];
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var names = folderIds.Select((_, i) => "$f" + i.ToString(CultureInfo.InvariantCulture)).ToList();
        // The page of conversations is chosen from a few columns of the listed messages; the summaries and the
        // aggregates are then read for the conversations of that page only.
        command.CommandText = $"""
            WITH listed AS (
                SELECT m.id, m.thread_id, m.date_utc, m.flags
                FROM messages m
                WHERE m.folder_id IN ({string.Join(", ", names)}) AND m.uid_validity = (SELECT uid_validity FROM folders WHERE id = m.folder_id) AND m.outside_window = 0
                  AND NOT EXISTS (SELECT 1 FROM snoozes z WHERE z.message_id = m.id)),
            ranked AS (
                SELECT id, thread_id, date_utc,
                       ROW_NUMBER() OVER (PARTITION BY thread_id ORDER BY date_utc DESC, id DESC) AS position,
                       SUM(CASE WHEN (flags & 1) = 0 THEN 1 ELSE 0 END) OVER (PARTITION BY thread_id) AS unread
                FROM listed),
            page AS (
                SELECT id, thread_id, unread FROM ranked
                WHERE position = 1 AND ($unreadOnly = 0 OR unread > 0){(after is null ? string.Empty : " AND (date_utc, id) < ($afterDate, $afterId)")}
                ORDER BY date_utc DESC, id DESC LIMIT $limit OFFSET $offset),
            aggregates AS (
                SELECT thread_id, MAX(CASE WHEN (flags & 2) <> 0 THEN 1 ELSE 0 END) AS flagged, GROUP_CONCAT(id) AS folder_keys
                FROM listed WHERE thread_id IN (SELECT thread_id FROM page)
                GROUP BY thread_id)
            SELECT {QualifiedMessageColumns}, page.unread, a.flagged, a.folder_keys,
                   (SELECT COUNT(DISTINCT COALESCE(x.message_id, x.id)) FROM messages x JOIN folders xf ON xf.id = x.folder_id
                    WHERE x.thread_id = page.thread_id AND xf.role NOT IN ({ConversationExcludedRoles})) AS total
            FROM page JOIN messages m ON m.id = page.id JOIN aggregates a ON a.thread_id = page.thread_id
            ORDER BY m.date_utc DESC, m.id DESC;
            """;
        for (var i = 0; i < names.Count; i++)
        {
            command.Parameters.AddWithValue(names[i], folderIds[i].Value);
        }

        if (after is { } cursor)
        {
            command.Parameters.AddWithValue("$afterDate", cursor.Date.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$afterId", cursor.Key.Value);
        }

        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        command.Parameters.AddWithValue("$unreadOnly", unreadOnly ? 1 : 0);
        var result = new List<MessageSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var summary = ReadMessage(reader);
            var unread = reader.GetInt32(MessageColumnCount);
            var flagged = reader.GetInt32(MessageColumnCount + 1) != 0;
            var keys = reader.GetString(MessageColumnCount + 2).Split(',').Select(k => new MessageKey(long.Parse(k, CultureInfo.InvariantCulture))).ToList();
            var total = Math.Max(reader.GetInt32(MessageColumnCount + 3), keys.Count);
            result.Add(summary with { Conversation = new Conversation(summary.ThreadId, total, unread, flagged, keys) });
        }

        return (IReadOnlyList<MessageSummary>)result;
    }, cancellationToken);

    public Task<IReadOnlyList<MessageSummary>> GetConversationAsync(AccountId accountId, long threadId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // Copies of one message (Gmail labels: Inbox, All Mail, Starred) appear once, preferably outside "All".
        command.CommandText = $"""
            SELECT {QualifiedMessageColumns}, fo.role FROM messages m JOIN folders fo ON fo.id = m.folder_id
            WHERE fo.account_id = $account AND m.thread_id = $thread AND m.uid_validity = fo.uid_validity
              AND fo.role NOT IN ({ConversationExcludedRoles})
            ORDER BY m.date_utc, m.id;
            """;
        command.Parameters.AddWithValue("$account", accountId.ToString());
        command.Parameters.AddWithValue("$thread", threadId);
        var rows = new List<(MessageSummary Summary, SpecialFolder Role)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((ReadMessage(reader), (SpecialFolder)reader.GetInt32(MessageColumnCount)));
            }
        }

        return (IReadOnlyList<MessageSummary>)rows
            .GroupBy(r => r.Summary.MessageIdHeader is { } id ? "id:" + id : "key:" + r.Summary.Key.Value.ToString(CultureInfo.InvariantCulture))
            .Select(g => g.OrderBy(r => r.Role is SpecialFolder.All or SpecialFolder.Flagged ? 1 : 0).ThenBy(r => r.Summary.Key.Value).First().Summary)
            .OrderBy(s => s.Date).ThenBy(s => s.Key.Value)
            .ToList();
    }, cancellationToken);

    public Task<IReadOnlyList<MessageKey>> GetUncachedKeysAsync(FolderId folderId, int limit, long maxSize, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.id FROM (
                SELECT m.id, m.size, m.date_utc FROM messages m
                WHERE m.folder_id = $f AND m.uid_validity = (SELECT uid_validity FROM folders WHERE id = $f) AND m.outside_window = 0
                ORDER BY m.date_utc DESC, m.id DESC LIMIT $limit) n
            WHERE n.size <= $max AND NOT EXISTS (SELECT 1 FROM message_contents c WHERE c.message_id = n.id)
            ORDER BY n.date_utc DESC, n.id DESC;
            """;
        command.Parameters.AddWithValue("$f", folderId.Value);
        command.Parameters.AddWithValue("$max", maxSize);
        command.Parameters.AddWithValue("$limit", limit);
        var keys = new List<MessageKey>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            keys.Add(new MessageKey(reader.GetInt64(0)));
        }

        return (IReadOnlyList<MessageKey>)keys;
    }, cancellationToken);

    public Task<IReadOnlyList<uint>> GetUnthreadedUidsAsync(FolderId folderId, int limit, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT uid FROM messages WHERE folder_id = $f AND threaded = 0
              AND uid_validity = (SELECT uid_validity FROM folders WHERE id = $f)
            ORDER BY uid DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$f", folderId.Value);
        command.Parameters.AddWithValue("$limit", limit);
        var uids = new List<uint>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            uids.Add((uint)reader.GetInt64(0));
        }

        return (IReadOnlyList<uint>)uids;
    }, cancellationToken);

    public Task ApplyThreadingAsync(FolderId folderId, IReadOnlyList<RemoteMessage> messages, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(messages);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var owner = await OwnerOfFolderAsync(connection, transaction, folderId.Value, cancellationToken);
        foreach (var message in messages)
        {
            await using var select = connection.CreateCommand();
            select.Transaction = transaction;
            select.CommandText = """
                SELECT id FROM messages WHERE folder_id = $f AND uid = $uid
                  AND uid_validity = (SELECT uid_validity FROM folders WHERE id = $f) AND threaded = 0;
                """;
            select.Parameters.AddWithValue("$f", folderId.Value);
            select.Parameters.AddWithValue("$uid", (long)message.Uid);
            if (await select.ExecuteScalarAsync(cancellationToken) is long id)
            {
                await ThreadAsync(connection, transaction, owner, id, message, cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<uint>> GetUnclassifiedUidsAsync(FolderId folderId, int limit, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT uid FROM messages WHERE folder_id = $f AND mail_kind = 0
              AND uid_validity = (SELECT uid_validity FROM folders WHERE id = $f)
            ORDER BY uid DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$f", folderId.Value);
        command.Parameters.AddWithValue("$limit", limit);
        var uids = new List<uint>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            uids.Add((uint)reader.GetInt64(0));
        }

        return (IReadOnlyList<uint>)uids;
    }, cancellationToken);

    public Task ApplyClassificationAsync(FolderId folderId, IReadOnlyList<RemoteMessage> messages, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(messages);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE messages SET mail_kind = $kind, list_id = $list
            WHERE folder_id = $f AND uid = $uid AND uid_validity = (SELECT uid_validity FROM folders WHERE id = $f);
            """;
        var kind = update.Parameters.Add("$kind", SqliteType.Integer);
        var list = update.Parameters.Add("$list", SqliteType.Text);
        var uid = update.Parameters.Add("$uid", SqliteType.Integer);
        update.Parameters.AddWithValue("$f", folderId.Value);
        foreach (var message in messages.Where(m => m.Kind != MailKind.Unknown))
        {
            kind.Value = (long)message.Kind;
            list.Value = (object?)message.ListId ?? DBNull.Value;
            uid.Value = (long)message.Uid;
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<string>> GetReferencesAsync(MessageKey key, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT references_text, in_reply_to FROM messages WHERE id = $id;";
        command.Parameters.AddWithValue("$id", key.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return (IReadOnlyList<string>)[];
        }

        var stored = !reader.IsDBNull(0) ? reader.GetString(0) : !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty;
        return [.. stored.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(id => $"<{id}>")];
    }, cancellationToken);

    /// <summary>Account (id and address) that owns a folder: conversations never cross accounts.</summary>
    private static async Task<(string AccountId, string Address)> OwnerOfFolderAsync(SqliteConnection connection, SqliteTransaction transaction, long folderId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT a.id, a.email FROM folders f JOIN accounts a ON a.id = f.account_id WHERE f.id = $f;";
        command.Parameters.AddWithValue("$f", folderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetString(0), reader.GetString(1)) : (string.Empty, string.Empty);
    }

    /// <summary>Stores the conversation headers of a stored message and puts it into its conversation.</summary>
    private static async Task ThreadAsync(SqliteConnection connection, SqliteTransaction transaction, (string AccountId, string Address) owner, long id, RemoteMessage message, CancellationToken cancellationToken)
    {
        var own = ConversationRules.NormalizeMessageId(message.MessageIdHeader);
        var parent = ConversationRules.NormalizeMessageId(message.InReplyTo);
        var references = message.References.Select(ConversationRules.NormalizeMessageId).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (references.Count > ConversationRules.MaxReferences)
        {
            // The root and the closest ancestors matter most.
            references = [.. references.Take(5), .. references.TakeLast(ConversationRules.MaxReferences - 5)];
        }

        var subject = ConversationRules.NormalizeSubject(message.Subject);
        await ExecuteAsync(
            connection,
            transaction,
            "UPDATE messages SET in_reply_to = $parent, references_text = $refs, thread_subject = $subject WHERE id = $id;",
            cancellationToken,
            ("$parent", (object?)parent ?? DBNull.Value),
            ("$refs", references.Count == 0 ? DBNull.Value : string.Join(' ', references)),
            ("$subject", subject),
            ("$id", id));

        var pointed = references.Concat(parent is null ? [] : [parent]).Distinct(StringComparer.Ordinal).ToList();
        await ExecuteAsync(connection, transaction, "DELETE FROM message_refs WHERE message_id = $id;", cancellationToken, ("$id", id));
        foreach (var reference in pointed)
        {
            await ExecuteAsync(connection, transaction, "INSERT INTO message_refs (message_id, ref) VALUES ($id, $ref);", cancellationToken, ("$id", id), ("$ref", reference));
        }

        var threads = new SortedSet<long>();
        var related = references.Concat(parent is null ? [] : [parent]).Concat(own is null ? [] : [own]).Distinct(StringComparer.Ordinal).ToList();
        if (related.Count > 0)
        {
            // Ancestors, and copies of this very message in other folders.
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            // Message-IDs are stored as received, with or without angle brackets.
            related = [.. related, .. related.Select(r => "<" + r + ">")];
            var names = related.Select((_, i) => "$r" + i.ToString(CultureInfo.InvariantCulture)).ToList();
            command.CommandText = $"""
                SELECT DISTINCT m.thread_id FROM messages m JOIN folders fo ON fo.id = m.folder_id
                WHERE fo.account_id = $account AND m.id <> $id AND m.threaded = 1 AND m.message_id IN ({string.Join(", ", names)});
                """;
            command.Parameters.AddWithValue("$account", owner.AccountId);
            command.Parameters.AddWithValue("$id", id);
            for (var i = 0; i < names.Count; i++)
            {
                command.Parameters.AddWithValue(names[i], related[i]);
            }

            await ReadThreadsAsync(command, threads, cancellationToken);
        }

        if (own is not null)
        {
            // Replies stored before the message they answer (In-Reply-To or References).
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT DISTINCT m.thread_id FROM message_refs r JOIN messages m ON m.id = r.message_id JOIN folders fo ON fo.id = m.folder_id
                WHERE r.ref = $own AND fo.account_id = $account AND m.id <> $id AND m.threaded = 1;
                """;
            command.Parameters.AddWithValue("$account", owner.AccountId);
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$own", own);
            await ReadThreadsAsync(command, threads, cancellationToken);
        }

        if (threads.Count == 0 && ConversationRules.IsReplySubject(message.Subject) && subject.Length > 0)
        {
            threads.UnionWith(await SubjectMatchAsync(connection, transaction, owner, id, subject, message, cancellationToken));
        }

        var target = threads.Count == 0 ? id : threads.Min;
        foreach (var other in threads.Where(t => t != target))
        {
            await ExecuteAsync(connection, transaction, "UPDATE messages SET thread_id = $target WHERE thread_id = $other;", cancellationToken, ("$target", target), ("$other", other));
        }

        await ExecuteAsync(connection, transaction, "UPDATE messages SET thread_id = $target, threaded = 1 WHERE id = $id;", cancellationToken, ("$target", target), ("$id", id));
    }

    /// <summary>A conversation with the same subject, close in time, with a correspondent in common (not the account itself).</summary>
    private static async Task<IEnumerable<long>> SubjectMatchAsync(SqliteConnection connection, SqliteTransaction transaction, (string AccountId, string Address) owner, long id, string subject, RemoteMessage message, CancellationToken cancellationToken)
    {
        var people = Correspondents(message.From?.Address, message.To.Select(a => a.Address), owner.Address);
        if (people.Count == 0)
        {
            return [];
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT m.thread_id, m.from_address, m.to_json FROM messages m JOIN folders fo ON fo.id = m.folder_id
            WHERE fo.account_id = $account AND m.id <> $id AND m.threaded = 1 AND m.thread_subject = $subject
              AND m.date_utc BETWEEN $from AND $to
            ORDER BY m.date_utc DESC LIMIT 20;
            """;
        var date = message.Date.ToUnixTimeSeconds();
        var window = (long)ConversationRules.SubjectWindow.TotalSeconds;
        command.Parameters.AddWithValue("$account", owner.AccountId);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$subject", subject);
        command.Parameters.AddWithValue("$from", date - window);
        command.Parameters.AddWithValue("$to", date + window);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var to = JsonSerializer.Deserialize<List<string?[]>>(reader.GetString(2))?.Select(p => p.Length == 2 ? p[1] : null) ?? [];
            var theirs = Correspondents(reader.IsDBNull(1) ? null : reader.GetString(1), to, owner.Address);
            if (theirs.Overlaps(people))
            {
                return [reader.GetInt64(0)];
            }
        }

        return [];
    }

    private static HashSet<string> Correspondents(string? from, IEnumerable<string?> to, string accountAddress) =>
        to.Append(from).OfType<string>()
            .Select(a => a.Trim().ToLowerInvariant())
            .Where(a => a.Length > 0 && !a.Equals(accountAddress, StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.Ordinal);

    private static async Task ReadThreadsAsync(SqliteCommand command, SortedSet<long> threads, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(0))
            {
                threads.Add(reader.GetInt64(0));
            }
        }
    }
}

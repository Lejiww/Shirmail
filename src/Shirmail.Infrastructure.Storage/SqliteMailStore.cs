// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Storage;

/// <summary>SQLite implementation of <see cref="IMailStore"/>. Writes of one sync pass are transactional.</summary>
public sealed partial class SqliteMailStore : IMailStore
{
    private const string MessageColumns =
        "id, folder_id, uid, uid_validity, subject, from_name, from_address, to_json, date_utc, preview, flags, has_attachments, size, message_id, thread_id";

    /// <summary>Number of columns in <see cref="MessageColumns"/>: the first column read after them.</summary>
    private const int MessageColumnCount = 15;

    private const string FolderColumns = "id, account_id, path, name, delimiter, role, unread_count, total_count, selectable";

    /// <summary>Statements with a list of values are cut into chunks below the SQLite parameter limit.</summary>
    private const int ChunkSize = 400;

    /// <summary>Correspondents are learned from the messages of this period.</summary>
    private static readonly TimeSpan CorrespondentPeriod = TimeSpan.FromDays(3 * 365);

    /// <summary><see cref="MessageColumns"/> qualified by the alias <c>m</c>.</summary>
    private static readonly string QualifiedMessageColumns = string.Join(", ", MessageColumns.Split(", ").Select(c => "m." + c));

    private readonly SqliteDatabase _database;
    private readonly TimeProvider _time;

    /// <summary>
    /// Changes made on this device, by folder. Counted inside the transaction, so that a synchronization saved after it
    /// sees them, and once more after it, for one that started to read while the transaction was being written.
    /// </summary>
    private readonly ConcurrentDictionary<long, long> _localChanges = new();

    public SqliteMailStore(SqliteDatabase database, TimeProvider? time = null)
    {
        _database = database;
        _time = time ?? TimeProvider.System;
    }

    public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(AccountId accountId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        return await ReadFoldersAsync(connection, accountId, null, cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<MailFolder>> GetAllFoldersAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<MailFolder>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {FolderColumns} FROM folders;";
        var result = new List<MailFolder>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(ReadFolder(reader));
        }

        // Each account's folders in the order GetFoldersAsync gives them.
        return [.. result.GroupBy(f => f.AccountId).SelectMany(g => g.OrderBy(f => f.SortRank).ThenBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase))];
    }, cancellationToken);

    public Task<MailFolder?> GetFolderAsync(FolderId folderId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {FolderColumns} FROM folders WHERE id = $id;";
        command.Parameters.AddWithValue("$id", folderId.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadFolder(reader) : null;
    }, cancellationToken);

    public Task<MailFolder?> GetFolderByRoleAsync(AccountId accountId, SpecialFolder role, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {FolderColumns} FROM folders WHERE account_id = $account AND role = $role AND selectable = 1 ORDER BY id LIMIT 1;";
        command.Parameters.AddWithValue("$account", accountId.ToString());
        command.Parameters.AddWithValue("$role", (int)role);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadFolder(reader) : null;
    }, cancellationToken);

    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(keys);
        await using var connection = await _database.OpenAsync(cancellationToken);
        return await ReadMessagesAsync(connection, null, keys, cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<Application.Compose.Correspondent>> GetCorrespondentsAsync(int limit, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            WITH seen(name, address, weight) AS (
                SELECT from_name, from_address, 1 FROM messages WHERE from_address IS NOT NULL AND from_address <> '' AND date_utc >= $since
                UNION ALL
                SELECT json_extract(j.value, '$[0]'), json_extract(j.value, '$[1]'), 3
                FROM messages m JOIN folders f ON f.id = m.folder_id AND f.role = {(int)SpecialFolder.Sent}, json_each(m.to_json) j
                WHERE m.date_utc >= $since)
            SELECT MAX(NULLIF(TRIM(name), '')), address, SUM(weight) AS score
            FROM seen WHERE address IS NOT NULL AND address <> ''
            GROUP BY LOWER(address) ORDER BY score DESC, LOWER(address) LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$since", (_time.GetUtcNow() - CorrespondentPeriod).ToUnixTimeSeconds());
        var result = new List<Application.Compose.Correspondent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new Application.Compose.Correspondent(new MailboxAddress(reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetString(1)), reader.GetInt32(2)));
        }

        return (IReadOnlyList<Application.Compose.Correspondent>)result;
    }, cancellationToken);

    public long LocalChangesOf(FolderId folderId) => _localChanges.GetValueOrDefault(folderId.Value);

    private void CountLocalChange(IEnumerable<long> folders)
    {
        foreach (var folder in folders)
        {
            _localChanges.AddOrUpdate(folder, 1, static (_, count) => count + 1);
        }
    }

    public Task<int> MarkFolderReadLocallyAsync(FolderId folderId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var changed = await ExecuteAsync(connection, transaction, "UPDATE messages SET flags = flags | 1 WHERE folder_id = $folder AND (flags & 1) = 0;", cancellationToken, ("$folder", folderId.Value));
        await ExecuteAsync(connection, transaction, "UPDATE folders SET unread_count = 0 WHERE id = $folder;", cancellationToken, ("$folder", folderId.Value));
        CountLocalChange([folderId.Value]);
        await transaction.CommitAsync(cancellationToken);
        CountLocalChange([folderId.Value]);
        return changed;
    }, cancellationToken);

    public Task<IReadOnlyList<MessageSummary>> SetFlagsLocallyAsync(IReadOnlyList<MessageKey> keys, MessageMarks add, MessageMarks remove, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(keys);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var changed = new List<MessageSummary>();
        await using var update = Prepare(connection, transaction, "UPDATE messages SET flags = $flags WHERE id = $id;", "$flags", "$id");
        var unreadDeltas = new Dictionary<long, int>();
        foreach (var message in await ReadMessagesAsync(connection, transaction, keys, cancellationToken))
        {
            var flags = (message.Flags | add) & ~remove;
            if (flags == message.Flags)
            {
                continue;
            }

            await RunAsync(update, cancellationToken, (long)flags, message.Key.Value);
            var unreadDelta = (message.IsUnread ? 1 : 0) - (flags.HasFlag(MessageMarks.Seen) ? 0 : 1);
            unreadDeltas[message.FolderId.Value] = unreadDeltas.GetValueOrDefault(message.FolderId.Value) + unreadDelta;
            changed.Add(message with { Flags = flags });
        }

        await using var counter = Prepare(connection, transaction, "UPDATE folders SET unread_count = MAX(0, unread_count - $delta) WHERE id = $folder;", "$delta", "$folder");
        foreach (var (folder, delta) in unreadDeltas.Where(d => d.Value != 0))
        {
            await RunAsync(counter, cancellationToken, delta, folder);
        }

        var touched = changed.Select(m => m.FolderId.Value).ToHashSet();
        CountLocalChange(touched);
        await transaction.CommitAsync(cancellationToken);
        CountLocalChange(touched);
        return (IReadOnlyList<MessageSummary>)changed;
    }, cancellationToken);

    public Task RemoveLocallyAsync(IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(keys);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var messages = await ReadMessagesAsync(connection, transaction, keys, cancellationToken);
        await DeleteByIdsAsync(connection, transaction, messages.Select(m => m.Key.Value).ToList(), cancellationToken);
        await using var counter = Prepare(
            connection,
            transaction,
            "UPDATE folders SET total_count = MAX(0, total_count - $count), unread_count = MAX(0, unread_count - $unread) WHERE id = $folder;",
            "$count",
            "$unread",
            "$folder");
        foreach (var folder in messages.GroupBy(m => m.FolderId.Value))
        {
            await RunAsync(counter, cancellationToken, folder.Count(), folder.Count(m => m.IsUnread), folder.Key);
        }

        var touched = messages.Select(m => m.FolderId.Value).ToHashSet();
        CountLocalChange(touched);
        await transaction.CommitAsync(cancellationToken);
        CountLocalChange(touched);
    }, cancellationToken);

    public Task<IReadOnlyList<MailFolder>> SaveFoldersAsync(AccountId accountId, IReadOnlyList<RemoteFolder> folders, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(folders);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var account = accountId.ToString();

        foreach (var folder in folders)
        {
            await using var upsert = connection.CreateCommand();
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO folders (account_id, path, name, delimiter, role, selectable)
                VALUES ($account, $path, $name, $delimiter, $role, $selectable)
                ON CONFLICT (account_id, path) DO UPDATE SET
                    name = excluded.name, delimiter = excluded.delimiter, role = excluded.role, selectable = excluded.selectable;
                """;
            upsert.Parameters.AddWithValue("$account", account);
            upsert.Parameters.AddWithValue("$path", folder.Path);
            upsert.Parameters.AddWithValue("$name", folder.Name);
            upsert.Parameters.AddWithValue("$delimiter", folder.Delimiter is { } d ? d.ToString() : DBNull.Value);
            upsert.Parameters.AddWithValue("$role", (int)folder.Role);
            upsert.Parameters.AddWithValue("$selectable", folder.IsSelectable ? 1 : 0);
            await upsert.ExecuteNonQueryAsync(cancellationToken);
        }

        // Folders deleted on the server lose their (cache-only) content.
        await using (var prune = connection.CreateCommand())
        {
            prune.Transaction = transaction;
            var names = folders.Select((_, i) => $"$p{i}").ToList();
            prune.CommandText = names.Count == 0
                ? "DELETE FROM folders WHERE account_id = $account;"
                : $"DELETE FROM folders WHERE account_id = $account AND path NOT IN ({string.Join(',', names)});";
            prune.Parameters.AddWithValue("$account", account);
            for (var i = 0; i < folders.Count; i++)
            {
                prune.Parameters.AddWithValue($"$p{i}", folders[i].Path);
            }

            await prune.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return await ReadFoldersAsync(connection, accountId, null, cancellationToken);
    }, cancellationToken);

    public Task RenameFolderPathAsync(AccountId accountId, string oldPath, string newPath, string newName, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentException.ThrowIfNullOrEmpty(oldPath);
        ArgumentException.ThrowIfNullOrEmpty(newPath);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await ExecuteAsync(
            connection,
            transaction,
            """
            UPDATE folders SET path = $new || substr(path, length($old) + 1)
            WHERE account_id = $account AND (path = $old OR substr(path, 1, length($old) + 1) = $old || delimiter);
            """,
            cancellationToken,
            ("$account", accountId.ToString()),
            ("$old", oldPath),
            ("$new", newPath));
        await ExecuteAsync(connection, transaction, "UPDATE folders SET name = $name WHERE account_id = $account AND path = $new;", cancellationToken, ("$account", accountId.ToString()), ("$new", newPath), ("$name", newName));
        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlySet<FolderId>> GetExpandedFoldersAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlySet<FolderId>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT folder_id FROM expanded_folders;";
        var result = new HashSet<FolderId>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new FolderId(reader.GetInt64(0)));
        }

        return result;
    }, cancellationToken);

    public Task SetFolderExpandedAsync(FolderId folderId, bool expanded, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await ExecuteAsync(
            connection,
            transaction,
            expanded
                ? "INSERT OR IGNORE INTO expanded_folders (folder_id) SELECT id FROM folders WHERE id = $id;"
                : "DELETE FROM expanded_folders WHERE folder_id = $id;",
            cancellationToken,
            ("$id", folderId.Value));
        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);
    public Task<FolderSyncState> GetSyncStateAsync(FolderId folderId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.uid_validity,
                   COALESCE((SELECT MAX(uid) FROM messages m WHERE m.folder_id = f.id AND m.uid_validity = f.uid_validity AND m.outside_window = 0), 0),
                   COALESCE((SELECT MIN(uid) FROM messages m WHERE m.folder_id = f.id AND m.uid_validity = f.uid_validity AND m.outside_window = 0), 0),
                   (SELECT COUNT(*) FROM messages m WHERE m.folder_id = f.id AND m.uid_validity = f.uid_validity AND m.outside_window = 0),
                   f.highest_modseq,
                   f.uid_next
            FROM folders f WHERE f.id = $id;
            """;
        command.Parameters.AddWithValue("$id", folderId.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new FolderSyncState((uint)reader.GetInt64(0), (uint)reader.GetInt64(1), (uint)reader.GetInt64(2), reader.GetInt32(3), (ulong)Math.Max(0, reader.GetInt64(4))) { ReadUpTo = (uint)reader.GetInt64(5) }
            : new FolderSyncState(0, 0, 0, 0);
    }, cancellationToken);

    public Task UpdateCountsAsync(AccountId accountId, IReadOnlyDictionary<string, FolderCounts> counts, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(counts);
        if (counts.Count == 0)
        {
            return;
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var update = Prepare(
            connection,
            transaction,
            "UPDATE folders SET total_count = $total, unread_count = $unread WHERE account_id = $account AND path = $path;",
            "$total",
            "$unread",
            "$account",
            "$path");
        var account = accountId.ToString();
        foreach (var (path, value) in counts)
        {
            await RunAsync(update, cancellationToken, value.Total, value.Unread, account, path);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task ApplySyncAsync(FolderSyncBatch batch, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(batch);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var folder = batch.FolderId.Value;
        var validity = (long)batch.Status.UidValidity;

        // UIDVALIDITY change: every cached UID is meaningless now; drop the folder cache.
        await ExecuteAsync(connection, transaction, "DELETE FROM messages WHERE folder_id = $f AND uid_validity <> $v;", cancellationToken, ("$f", folder), ("$v", validity));

        // Changed on this device since the server was asked: what it answered may be older. Read inside the transaction,
        // so that no local change can slip in between.
        var outdated = batch.LocalChanges is { } known && known != LocalChangesOf(batch.FolderId);
        var unreadChange = batch.KnownWindow is null ? 0 : batch.NewMessages.Count(m => !m.Flags.HasFlag(MessageMarks.Seen));
        var totalChange = batch.KnownWindow is null ? 0 : batch.NewMessages.Count;
        if (batch.KnownWindow is { } window && !outdated)
        {
            var cached = new List<(long Id, long Uid, long Flags)>();
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = "SELECT id, uid, flags FROM messages WHERE folder_id = $f AND uid >= $from;";
                select.Parameters.AddWithValue("$f", folder);
                select.Parameters.AddWithValue("$from", (long)window.FromUid);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    cached.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)));
                }
            }

            var removed = new List<long>();
            await using var update = Prepare(connection, transaction, "UPDATE messages SET flags = $flags WHERE id = $id;", "$flags", "$id");
            foreach (var (id, uid, flags) in cached)
            {
                if (window.Pending.Contains((uint)uid))
                {
                    // Changed locally, not confirmed by the server yet: the local state stands.
                    continue;
                }

                if (!window.Flags.TryGetValue((uint)uid, out var serverFlags))
                {
                    // An incremental window lists the changed messages only: an unchanged one is still present.
                    if (window.Present?.Contains((uint)uid) != true)
                    {
                        removed.Add(id);
                        totalChange--;
                        unreadChange -= Unread(flags);
                    }
                }
                else if ((long)serverFlags != flags)
                {
                    await RunAsync(update, cancellationToken, (long)serverFlags, id);
                    unreadChange += Unread((long)serverFlags) - Unread(flags);
                }
            }

            await DeleteByIdsAsync(connection, transaction, removed, cancellationToken);
        }

        var owner = batch.NewMessages.Count > 0 ? await OwnerOfFolderAsync(connection, transaction, folder, cancellationToken) : default;
        await using var insert = Prepare(
            connection,
            transaction,
            """
            INSERT INTO messages (folder_id, uid, uid_validity, message_id, subject, from_name, from_address, to_json, date_utc, preview, flags, has_attachments, size, outside_window, mail_kind, list_id)
            VALUES ($f, $uid, $v, $mid, $subject, $fromName, $fromAddress, $to, $date, $preview, $flags, $attachments, $size, $outside, $kind, $list)
            ON CONFLICT (folder_id, uid_validity, uid) DO UPDATE SET flags = excluded.flags, outside_window = MIN(outside_window, excluded.outside_window),
              mail_kind = CASE WHEN excluded.mail_kind <> 0 THEN excluded.mail_kind ELSE mail_kind END,
              list_id = CASE WHEN excluded.mail_kind <> 0 THEN excluded.list_id ELSE list_id END
            RETURNING id, threaded;
            """,
            "$f", "$uid", "$v", "$mid", "$subject", "$fromName", "$fromAddress", "$to", "$date", "$preview", "$flags", "$attachments", "$size", "$outside", "$kind", "$list");
        await using var arrived = Prepare(
            connection,
            transaction,
            $"INSERT OR IGNORE INTO arrivals (message_id) SELECT m.id FROM messages m JOIN folders f ON f.id = m.folder_id WHERE m.id = $id AND f.role = {(int)SpecialFolder.Inbox};",
            "$id");
        foreach (var message in batch.NewMessages)
        {
            Bind(
                insert,
                folder,
                (long)message.Uid,
                validity,
                message.MessageIdHeader,
                message.Subject,
                message.From?.Name,
                message.From?.Address,
                JsonSerializer.Serialize(message.To.Select(a => new[] { a.Name, a.Address })),
                message.Date.ToUnixTimeSeconds(),
                message.Preview,
                (long)message.Flags,
                message.HasAttachments ? 1 : 0,
                message.Size,
                batch.OutsideWindow ? 1 : 0,
                (long)message.Kind,
                message.ListId);
            long id;
            bool threaded;
            await using (var inserted = await insert.ExecuteReaderAsync(cancellationToken))
            {
                await inserted.ReadAsync(cancellationToken);
                id = inserted.GetInt64(0);
                threaded = inserted.GetInt64(1) != 0;
            }

            if (!threaded)
            {
                await ThreadAsync(connection, transaction, owner, id, message, cancellationToken);
            }

            if (batch.NewFrom is { } newFrom && message.Uid >= newFrom && !message.Flags.HasFlag(MessageMarks.Seen))
            {
                await RunAsync(arrived, cancellationToken, id);
            }
        }

        // Messages found by a server search: only record their UIDVALIDITY; counters and window bounds belong to the synchronization.
        // highest_modseq is the modification sequence up to which the window's flags are known (FolderSyncState.FlagsModSeq):
        // set only by a batch that says so, forgotten with the UIDVALIDITY.
        if (batch.OutsideWindow)
        {
            await ExecuteAsync(
                connection,
                transaction,
                """
                UPDATE folders SET highest_modseq = CASE WHEN uid_validity = $v THEN highest_modseq ELSE 0 END,
                    uid_next = CASE WHEN uid_validity = $v THEN uid_next ELSE 0 END, uid_validity = $v WHERE id = $f;
                """,
                cancellationToken,
                ("$v", validity),
                ("$f", folder));
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        var readUpTo = batch.ReadUpTo is { } upTo ? (object)(long)upTo : DBNull.Value;

        // The server's counters do not know what this device has changed and not sent, or has just changed: the counters
        // on screen then only follow what this batch brings.
        if (outdated || batch.KnownWindow is { Pending.Count: > 0 })
        {
            await ExecuteAsync(
                connection,
                transaction,
                """
                UPDATE folders SET highest_modseq = CASE WHEN uid_validity = $v THEN highest_modseq ELSE 0 END, uid_validity = $v,
                    uid_next = CASE WHEN $next IS NOT NULL THEN $next WHEN uid_validity = $v THEN uid_next ELSE 0 END,
                    total_count = MAX(0, total_count + $total), unread_count = MAX(0, unread_count + $unread) WHERE id = $f;
                """,
                cancellationToken,
                ("$v", validity),
                ("$next", readUpTo),
                ("$total", totalChange),
                ("$unread", unreadChange),
                ("$f", folder));
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        await ExecuteAsync(
            connection,
            transaction,
            """
            UPDATE folders SET highest_modseq = CASE WHEN $modseq IS NOT NULL THEN $modseq WHEN uid_validity = $v THEN highest_modseq ELSE 0 END,
                uid_validity = $v, uid_next = CASE WHEN $next IS NOT NULL THEN $next WHEN uid_validity = $v THEN uid_next ELSE 0 END, total_count = $count, unread_count = $unread WHERE id = $f;
            """,
            cancellationToken,
            ("$v", validity),
            ("$next", readUpTo),
            ("$modseq", batch.FlagsModSeq is { } modSeq ? (object)(long)Math.Min(modSeq, long.MaxValue) : DBNull.Value),
            ("$count", batch.Status.Count),
            ("$unread", batch.Status.Unread),
            ("$f", folder));

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<Arrivals> GetArrivalsAsync(AccountId accountId, int limit, CancellationToken cancellationToken, IReadOnlyCollection<MessageKey>? among = null) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, (m.flags & 1) = 0 AND NOT EXISTS (SELECT 1 FROM snoozes z WHERE z.message_id = m.id)
            FROM arrivals a JOIN messages m ON m.id = a.message_id JOIN folders f ON f.id = m.folder_id
            WHERE f.account_id = $account
            ORDER BY m.date_utc DESC, m.id DESC;
            """;
        command.Parameters.AddWithValue("$account", accountId.ToString());
        var wanted = among?.ToHashSet();
        var keys = new List<MessageKey>();
        var toTell = new List<MessageKey>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var key = new MessageKey(reader.GetInt64(0));
                if (wanted?.Contains(key) == false)
                {
                    continue;
                }

                keys.Add(key);
                if (reader.GetInt64(1) != 0)
                {
                    toTell.Add(key);
                }
            }
        }

        if (keys.Count == 0)
        {
            return Arrivals.None;
        }

        var named = toTell.Take(limit).ToList();
        var newest = named.Count == 0 ? [] : (await GetMessagesAsync(named, cancellationToken)).OrderBy(m => named.IndexOf(m.Key)).ToList();
        return new Arrivals(toTell.Count, newest, keys);
    }, cancellationToken);

    public Task ForgetArrivalsAsync(IReadOnlyCollection<MessageKey> messages, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0)
        {
            return;
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var forget = Prepare(connection, transaction, "DELETE FROM arrivals WHERE message_id = $id;", "$id");
        foreach (var key in messages)
        {
            await RunAsync(forget, cancellationToken, key.Value);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    private static int Unread(long flags) => (flags & (long)MessageMarks.Seen) == 0 ? 1 : 0;

    /// <summary>The ORDER BY of a message list (the id breaks ties so pages never overlap).</summary>
    private static string OrderBy(MessageOrder order) => order switch
    {
        MessageOrder.Oldest => "m.date_utc ASC, m.id ASC",
        MessageOrder.Sender => "LOWER(COALESCE(NULLIF(m.from_name, ''), m.from_address, '')) ASC, m.date_utc DESC, m.id DESC",
        MessageOrder.Largest => "m.size DESC, m.date_utc DESC, m.id DESC",
        MessageOrder.UnreadFirst => "(m.flags & 1) ASC, m.date_utc DESC, m.id DESC",
        _ => "m.date_utc DESC, m.id DESC",
    };

    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(FolderId folderId, int offset, int limit, bool unreadOnly, CancellationToken cancellationToken, MessageOrder order = MessageOrder.Newest) =>
        ReadMessageListAsync([folderId], OrderBy(order), limit, offset, null, unreadOnly, cancellationToken);

    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(IReadOnlyList<FolderId> folderIds, int offset, int limit, bool unreadOnly, CancellationToken cancellationToken, MessageOrder order = MessageOrder.Newest) =>
        ReadMessageListAsync(folderIds, OrderBy(order), limit, offset, null, unreadOnly, cancellationToken);

    public Task<IReadOnlyList<MessageSummary>> GetMessagesAfterAsync(IReadOnlyList<FolderId> folderIds, ListCursor after, int limit, bool unreadOnly, CancellationToken cancellationToken) =>
        ReadMessageListAsync(folderIds, OrderBy(MessageOrder.Newest), limit, 0, after, unreadOnly, cancellationToken);

    /// <summary>
    /// A page of the messages listed in folders, in <paramref name="orderBy"/>: after <paramref name="offset"/> rows, or
    /// (newest first only) after the row <paramref name="after"/>, which the index on (folder, date, id) reaches directly.
    /// </summary>
    private Task<IReadOnlyList<MessageSummary>> ReadMessageListAsync(IReadOnlyList<FolderId> folderIds, string orderBy, int limit, int offset, ListCursor? after, bool unreadOnly, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        if (folderIds.Count == 0)
        {
            return (IReadOnlyList<MessageSummary>)[];
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var names = folderIds.Select((_, i) => "$f" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var inFolders = names.Count == 1 ? "m.folder_id = $f0" : $"m.folder_id IN ({string.Join(", ", names)})";
        var afterRow = after is null ? string.Empty : "AND (m.date_utc, m.id) < ($afterDate, $afterId)";
        command.CommandText = $"""
            SELECT {MessageColumns} FROM messages m
            WHERE {inFolders} AND m.uid_validity = (SELECT uid_validity FROM folders WHERE id = m.folder_id) AND m.outside_window = 0
              AND NOT EXISTS (SELECT 1 FROM snoozes z WHERE z.message_id = m.id)
              AND ($unreadOnly = 0 OR (m.flags & 1) = 0)
              {afterRow}
            ORDER BY {orderBy} LIMIT $limit OFFSET $offset;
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

        command.Parameters.AddWithValue("$unreadOnly", unreadOnly ? 1 : 0);
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        var result = new List<MessageSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(ReadMessage(reader));
        }

        return (IReadOnlyList<MessageSummary>)result;
    }, cancellationToken);

    public Task<IReadOnlySet<uint>> GetCachedUidsAsync(FolderId folderId, uint uidValidity, CancellationToken cancellationToken) => Task.Run<IReadOnlySet<uint>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT uid FROM messages WHERE folder_id = $f AND uid_validity = $v;";
        command.Parameters.AddWithValue("$f", folderId.Value);
        command.Parameters.AddWithValue("$v", (long)uidValidity);
        var uids = new HashSet<uint>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            uids.Add((uint)reader.GetInt64(0));
        }

        return uids;
    }, cancellationToken);

    public Task SnoozeAsync(IReadOnlyList<MessageKey> keys, DateTimeOffset until, bool unlessReplied, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(keys);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var insert = Prepare(connection, transaction, "INSERT INTO snoozes (message_id, until, unless_replied, set_at) VALUES ($id, $until, $unless, (SELECT coalesce(max(id), 0) FROM messages)) ON CONFLICT (message_id) DO UPDATE SET until = excluded.until, unless_replied = excluded.unless_replied, set_at = excluded.set_at;", "$id", "$until", "$unless");
        var at = until.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var key in keys)
        {
            await RunAsync(insert, cancellationToken, key.Value, at, unlessReplied ? 1 : 0);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<MessageKey>> UnsnoozeAsync(IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<MessageKey>>(async () =>
    {
        ArgumentNullException.ThrowIfNull(keys);
        var removed = new List<MessageKey>();
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var delete = Prepare(connection, transaction, "DELETE FROM snoozes WHERE message_id = $id;", "$id");
        foreach (var key in keys)
        {
            if (await RunAsync(delete, cancellationToken, key.Value) > 0)
            {
                removed.Add(key);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return removed;
    }, cancellationToken);

    public Task<IReadOnlyList<(MessageSummary Message, DateTimeOffset Until)>> GetSnoozedAsync(AccountId accountId, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<(MessageSummary, DateTimeOffset)>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {QualifiedMessageColumns}, s.until FROM snoozes s JOIN messages m ON m.id = s.message_id JOIN folders f ON f.id = m.folder_id
            WHERE f.account_id = $a ORDER BY s.until;
            """;
        command.Parameters.AddWithValue("$a", accountId.ToString());
        var result = new List<(MessageSummary, DateTimeOffset)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add((ReadMessage(reader), DateTimeOffset.Parse(reader.GetString(MessageColumnCount), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind)));
        }

        return result;
    }, cancellationToken);

    public Task<IReadOnlySet<MessageKey>> GetSnoozesUnlessRepliedAsync(AccountId accountId, CancellationToken cancellationToken) => Task.Run<IReadOnlySet<MessageKey>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT s.message_id FROM snoozes s JOIN messages m ON m.id = s.message_id JOIN folders f ON f.id = m.folder_id WHERE f.account_id = $a AND s.unless_replied = 1;";
        command.Parameters.AddWithValue("$a", accountId.ToString());
        var keys = new HashSet<MessageKey>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            keys.Add(new MessageKey(reader.GetInt64(0)));
        }

        return keys;
    }, cancellationToken);

    public Task<IReadOnlyList<(AccountId AccountId, MessageKey Key, bool Answered)>> GetDueSnoozesAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<(AccountId, MessageKey, bool)>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // Answered: a message of the same conversation, written by someone else than the account, that arrived on this
        // device after the snooze was set (no clock is compared) and is not older than the snoozed message.
        command.CommandText = """
            SELECT f.account_id, s.message_id,
                   s.unless_replied = 1 AND EXISTS (
                       SELECT 1 FROM messages r JOIN folders rf ON rf.id = r.folder_id JOIN accounts a ON a.id = rf.account_id
                       WHERE rf.account_id = f.account_id AND r.thread_id = m.thread_id AND r.id > s.set_at AND r.date_utc >= m.date_utc
                         AND lower(coalesce(r.from_address, '')) <> lower(a.email))
            FROM snoozes s JOIN messages m ON m.id = s.message_id JOIN folders f ON f.id = m.folder_id WHERE s.until <= $now;
            """;
        command.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        var result = new List<(AccountId, MessageKey, bool)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add((new AccountId(Guid.ParseExact(reader.GetString(0), "N")), new MessageKey(reader.GetInt64(1)), reader.GetInt64(2) != 0));
        }

        return result;
    }, cancellationToken);

    public Task<DateTimeOffset?> GetNextSnoozeAsync(CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MIN(s.until) FROM snoozes s JOIN messages m ON m.id = s.message_id;";
        return await command.ExecuteScalarAsync(cancellationToken) is string until
            ? DateTimeOffset.Parse(until, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind)
            : (DateTimeOffset?)null;
    }, cancellationToken);

    public Task RemoveByUidsAsync(FolderId folderId, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken) =>
        UpdateByUidsAsync("DELETE FROM messages", folderId, uidValidity, uids, cancellationToken);

    public Task SetSeenByUidsAsync(FolderId folderId, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken) =>
        UpdateByUidsAsync("UPDATE messages SET flags = flags | 1", folderId, uidValidity, uids, cancellationToken);

    private Task UpdateByUidsAsync(string statement, FolderId folderId, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(uids);
        if (uids.Count == 0)
        {
            return;
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        foreach (var chunk in uids.Chunk(ChunkSize))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var names = chunk.Select((_, i) => "$u" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
            command.CommandText = $"{statement} WHERE folder_id = $f AND uid_validity = $v AND uid IN ({string.Join(", ", names)});";
            command.Parameters.AddWithValue("$f", folderId.Value);
            command.Parameters.AddWithValue("$v", (long)uidValidity);
            for (var i = 0; i < chunk.Length; i++)
            {
                command.Parameters.AddWithValue(names[i], (long)chunk[i]);
            }

            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);
    public Task<MessageSummary?> GetMessageAsync(MessageKey key, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {MessageColumns} FROM messages WHERE id = $id;";
        command.Parameters.AddWithValue("$id", key.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadMessage(reader) : null;
    }, cancellationToken);

    public Task<MessageSummary?> FindByMessageIdAsync(AccountId accountId, string messageId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {MessageColumns} FROM messages
            WHERE message_id = $messageId AND folder_id IN (SELECT id FROM folders WHERE account_id = $account)
            ORDER BY date_utc DESC, id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$messageId", messageId);
        command.Parameters.AddWithValue("$account", accountId.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadMessage(reader) : null;
    }, cancellationToken);

    public Task<MessageKey?> FindByCalendarUidAsync(string uid, CancellationToken cancellationToken) => Task.Run<MessageKey?>(async () =>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uid);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id FROM message_contents c JOIN messages m ON m.id = c.message_id
            WHERE c.calendar_uid = $uid
            ORDER BY m.date_utc DESC, m.id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$uid", uid);
        return await command.ExecuteScalarAsync(cancellationToken) is long id ? new MessageKey(id) : null;
    }, cancellationToken);

    public Task<IReadOnlyList<ReceivedCalendarPart>> GetUnhandledCalendarPartsAsync(int limit, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<ReceivedCalendarPart>>(async () =>
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.message_id, f.account_id, m.from_address, c.calendar
            FROM message_contents c JOIN messages m ON m.id = c.message_id JOIN folders f ON f.id = m.folder_id
            WHERE c.calendar IS NOT NULL AND c.calendar_handled = 0
            ORDER BY c.message_id LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        var parts = new List<ReceivedCalendarPart>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            parts.Add(new ReceivedCalendarPart(new MessageKey(reader.GetInt64(0)), new AccountId(Guid.ParseExact(reader.GetString(1), "N")), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3)));
        }

        return parts;
    }, cancellationToken);

    public Task MarkCalendarPartsHandledAsync(IReadOnlyCollection<MessageKey> keys, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
        {
            return;
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE message_contents SET calendar_handled = 1 WHERE message_id = $id;";
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        foreach (var key in keys)
        {
            id.Value = key.Value;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<MessageContent?> GetContentAsync(MessageKey key, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT plain_text, had_html, cc_json, attachments_json, html, blocked_images, calendar, list_unsubscribe, one_click_unsubscribe, protection, protected_mime FROM message_contents WHERE message_id = $id;";
        command.Parameters.AddWithValue("$id", key.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new MessageContent(
            key,
            reader.GetString(0),
            reader.GetInt32(1) != 0,
            ReadAddresses(reader.GetString(2)),
            JsonSerializer.Deserialize<List<AttachmentInfo>>(reader.GetString(3)) ?? [],
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetInt32(5))
        {
            Calendar = reader.IsDBNull(6) ? null : reader.GetString(6),
            ListUnsubscribe = reader.IsDBNull(7) ? null : reader.GetString(7),
            OneClickUnsubscribe = reader.GetInt32(8) != 0,
            Protection = (MessageProtection)reader.GetInt32(9),
            ProtectedMime = reader.IsDBNull(10) ? null : (byte[])reader.GetValue(10),
        };
    }, cancellationToken);

    private const string ContentBytes = "length(CAST(c.plain_text AS BLOB)) + length(CAST(coalesce(c.html, '') AS BLOB)) + length(CAST(c.cc_json AS BLOB)) + length(CAST(c.attachments_json AS BLOB)) + length(CAST(coalesce(c.calendar, '') AS BLOB)) + coalesce(length(c.protected_mime), 0)";

    public Task<IReadOnlyList<StoredContent>> GetStoredContentAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<StoredContent>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT f.account_id, count(*), sum({ContentBytes})
            FROM message_contents c JOIN messages m ON m.id = c.message_id JOIN folders f ON f.id = m.folder_id
            GROUP BY f.account_id;
            """;
        var stored = new List<StoredContent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            stored.Add(new StoredContent(new AccountId(Guid.ParseExact(reader.GetString(0), "N")), reader.GetInt32(1), reader.GetInt64(2)));
        }

        return stored;
    }, cancellationToken);

    public Task<int> RemoveStoredContentAsync(AccountId accountId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        int removed;
        await using (var command = connection.CreateCommand())
        {
            // The calendar part of an invitation is what the calendar was filled from: it stays.
            command.CommandText = """
                DELETE FROM message_contents
                WHERE calendar IS NULL AND message_id IN (
                    SELECT m.id FROM messages m JOIN folders f ON f.id = m.folder_id WHERE f.account_id = $account);
                """;
            command.Parameters.AddWithValue("$account", accountId.Value.ToString("N"));
            removed = await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (removed > 0)
        {
            try
            {
                // Gives the room back to the device; when the database is busy, the room is simply used again later.
                await using var shrink = connection.CreateCommand();
                shrink.CommandText = "VACUUM;";
                await shrink.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (SqliteException)
            {
            }
        }

        return removed;
    }, cancellationToken);

    public Task SaveContentAsync(MessageContent content, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(content);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO message_contents (message_id, plain_text, had_html, cc_json, attachments_json, fetched_at, html, blocked_images, calendar, calendar_uid, list_unsubscribe, one_click_unsubscribe, protection, protected_mime)
            VALUES ($id, $text, $html, $cc, $attachments, $at, $markup, $blocked, $calendar, $calendarUid, $unsubscribe, $oneClick, $protection, $protected)
            ON CONFLICT (message_id) DO UPDATE SET plain_text = excluded.plain_text, had_html = excluded.had_html,
                cc_json = excluded.cc_json, attachments_json = excluded.attachments_json, fetched_at = excluded.fetched_at,
                html = excluded.html, blocked_images = excluded.blocked_images,
                list_unsubscribe = excluded.list_unsubscribe, one_click_unsubscribe = excluded.one_click_unsubscribe,
                protection = excluded.protection, protected_mime = excluded.protected_mime,
                calendar_handled = CASE WHEN message_contents.calendar IS excluded.calendar THEN message_contents.calendar_handled ELSE 0 END,
                calendar = excluded.calendar, calendar_uid = excluded.calendar_uid;
            UPDATE messages SET has_attachments = 1 WHERE id = $id AND $hasAttachments = 1 AND has_attachments = 0;
            """;
        command.Parameters.AddWithValue("$id", content.Key.Value);
        command.Parameters.AddWithValue("$text", content.PlainText);
        command.Parameters.AddWithValue("$html", content.HadHtml ? 1 : 0);
        command.Parameters.AddWithValue("$cc", JsonSerializer.Serialize(content.Cc.Select(a => new[] { a.Name, a.Address })));
        command.Parameters.AddWithValue("$attachments", JsonSerializer.Serialize(content.Attachments));
        command.Parameters.AddWithValue("$hasAttachments", content.Attachments.Count > 0 ? 1 : 0);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$markup", (object?)content.Html ?? DBNull.Value);
        command.Parameters.AddWithValue("$blocked", content.BlockedRemoteImages);
        command.Parameters.AddWithValue("$calendar", (object?)content.Calendar ?? DBNull.Value);
        command.Parameters.AddWithValue("$calendarUid", (object?)InvitationUid.Of(content.Calendar) ?? DBNull.Value);
        command.Parameters.AddWithValue("$unsubscribe", (object?)content.ListUnsubscribe ?? DBNull.Value);
        command.Parameters.AddWithValue("$oneClick", content.OneClickUnsubscribe ? 1 : 0);
        command.Parameters.AddWithValue("$protection", (int)content.Protection);
        command.Parameters.Add("$protected", SqliteType.Blob).Value = (object?)content.ProtectedMime ?? DBNull.Value;
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == SqliteConstraintForeignKey)
        {
            // The message was removed by a concurrent sync: nothing to cache.
        }
    }, cancellationToken);

    private static async Task<IReadOnlyList<MessageSummary>> ReadMessagesAsync(SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyList<MessageKey> keys, CancellationToken cancellationToken)
    {
        var result = new List<MessageSummary>(keys.Count);
        foreach (var chunk in keys.Chunk(500))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var names = chunk.Select((_, i) => $"$k{i}").ToList();
            command.CommandText = $"SELECT {MessageColumns} FROM messages WHERE id IN ({string.Join(',', names)});";
            for (var i = 0; i < chunk.Length; i++)
            {
                command.Parameters.AddWithValue(names[i], chunk[i].Value);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                result.Add(ReadMessage(reader));
            }
        }

        return result;
    }

    /// <summary>SQLITE_CONSTRAINT_FOREIGNKEY: the row refers to a row that no longer exists.</summary>
    private const int SqliteConstraintForeignKey = 787;

    /// <summary>A statement run several times in one transaction: prepared once, its parameters bound at each run.</summary>
    private static SqliteCommand Prepare(SqliteConnection connection, SqliteTransaction transaction, string sql, params string[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var name in parameters)
        {
            command.Parameters.AddWithValue(name, DBNull.Value);
        }

        return command;
    }

    /// <summary>Gives the parameters of a prepared statement their values, in order (null becomes NULL).</summary>
    private static void Bind(SqliteCommand command, params object?[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            command.Parameters[i].Value = values[i] ?? DBNull.Value;
        }
    }

    /// <summary>Runs a prepared statement with these values; returns the number of rows it changed.</summary>
    private static Task<int> RunAsync(SqliteCommand command, CancellationToken cancellationToken, params object?[] values)
    {
        Bind(command, values);
        return command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Deletes messages by id, in chunks.</summary>
    private static async Task DeleteByIdsAsync(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<long> ids, CancellationToken cancellationToken)
    {
        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var names = chunk.Select((_, i) => "$i" + i.ToString(CultureInfo.InvariantCulture)).ToList();
            command.CommandText = $"DELETE FROM messages WHERE id IN ({string.Join(", ", names)});";
            for (var i = 0; i < chunk.Length; i++)
            {
                command.Parameters.AddWithValue(names[i], chunk[i]);
            }

            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Runs one statement; returns the number of rows it changed.</summary>
    private static async Task<int> ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<IReadOnlyList<MailFolder>> ReadFoldersAsync(SqliteConnection connection, AccountId accountId, SqliteTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {FolderColumns} FROM folders WHERE account_id = $account;";
        command.Parameters.AddWithValue("$account", accountId.ToString());
        var result = new List<MailFolder>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(ReadFolder(reader));
        }

        return [.. result.OrderBy(f => f.SortRank).ThenBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static MailFolder ReadFolder(SqliteDataReader reader) => new(
        new FolderId(reader.GetInt64(0)),
        new AccountId(Guid.ParseExact(reader.GetString(1), "N")),
        reader.GetString(2),
        reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4)[0],
        (SpecialFolder)reader.GetInt32(5),
        reader.GetInt32(6),
        reader.GetInt32(7),
        reader.GetInt32(8) != 0);

    private static MessageSummary ReadMessage(SqliteDataReader reader) => new(
        new MessageKey(reader.GetInt64(0)),
        new FolderId(reader.GetInt64(1)),
        (uint)reader.GetInt64(2),
        (uint)reader.GetInt64(3),
        reader.GetString(4),
        reader.IsDBNull(6) ? null : new MailboxAddress(reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6)),
        ReadAddresses(reader.GetString(7)),
        DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(8)),
        reader.GetString(9),
        (MessageMarks)reader.GetInt64(10),
        reader.GetInt32(11) != 0,
        reader.GetInt64(12))
    {
        MessageIdHeader = reader.IsDBNull(13) ? null : reader.GetString(13),
        ThreadId = reader.IsDBNull(14) ? reader.GetInt64(0) : reader.GetInt64(14),
    };

    private static List<MailboxAddress> ReadAddresses(string json) =>
        JsonSerializer.Deserialize<List<string?[]>>(json)?
            .Where(pair => pair.Length == 2 && pair[1] is not null)
            .Select(pair => new MailboxAddress(pair[0], pair[1]!))
            .ToList() ?? [];
}

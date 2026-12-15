// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Storage;

/// <summary>
/// The Stacks page: the database groups the messages itself, so that a mailbox of any size is read without
/// loading it. The stack of each message is given by <see cref="MessageStacks.KeyOf"/>, called from SQL.
/// </summary>
public sealed partial class SqliteMailStore
{
    private const int SecondsPerWeek = 7 * 24 * 60 * 60;
    private const int SecondsPerDay = 24 * 60 * 60;

    public Task<IReadOnlyList<MessageStack>> GetStacksAsync(StackQuery query, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Folders.Count == 0)
        {
            return (IReadOnlyList<MessageStack>)[];
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        var exposures = query.Grouping == StackGrouping.Address ? await ReadExposuresAsync(connection, query, cancellationToken) : [];
        await using var command = StackCommand(connection, query);
        var now = query.Now.ToUnixTimeSeconds();
        var weeks = string.Join(", ", Enumerable.Range(0, MessageStack.Weeks).Select(age =>
            string.Create(CultureInfo.InvariantCulture, $"SUM(CASE WHEN date_utc <= {now} AND ({now} - date_utc) / {SecondsPerWeek} = {age} THEN 1 ELSE 0 END) OVER w")));
        command.CommandText = $"""
            {command.CommandText}
            SELECT * FROM (
              SELECT s.*,
                COUNT(*) OVER w, SUM(unread) OVER w, SUM(size) OVER w, SUM(answered) OVER w, MIN(date_utc) OVER w, MAX(bulk) OVER w,
                MAX(NULLIF(TRIM(from_name), '')) OVER w, {weeks},
                ROW_NUMBER() OVER (PARTITION BY k ORDER BY date_utc DESC, id DESC) AS rn
              FROM s WHERE k IS NOT NULL WINDOW w AS (PARTITION BY k)
            ) WHERE rn = 1;
            """;
        var stacks = new List<MessageStack>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var latest = ReadStackRow(reader);
            var key = reader.GetString(StackKeyColumn);
            var totals = StackKeyColumn + 5;
            var weekly = new int[MessageStack.Weeks];
            for (var age = 0; age < weekly.Length; age++)
            {
                weekly[weekly.Length - 1 - age] = reader.GetInt32(totals + 7 + age);
            }

            stacks.Add(new MessageStack(key, query.Grouping, latest)
            {
                Count = reader.GetInt32(totals),
                Unread = reader.GetInt32(totals + 1),
                Size = reader.GetInt64(totals + 2),
                Answered = reader.GetInt32(totals + 3),
                First = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(totals + 4)),
                HasBulkMail = reader.GetInt64(totals + 5) != 0,
                Name = string.IsNullOrWhiteSpace(latest.Message.From?.Name) ? (reader.IsDBNull(totals + 6) ? null : reader.GetString(totals + 6)) : latest.Message.From.Name,
                Weekly = weekly,
                Exposure = exposures.GetValueOrDefault(key),
            });
        }

        return (IReadOnlyList<MessageStack>)stacks;
    }, cancellationToken);

    public Task<StackDetails> GetStackDetailsAsync(StackQuery query, string key, int messages, int senders, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Folders.Count == 0)
        {
            return new StackDetails([], [], 0);
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        var rows = new List<StackRow>();
        await using (var command = StackCommand(connection, query))
        {
            command.CommandText += " SELECT * FROM s WHERE k = $key ORDER BY date_utc DESC, id DESC LIMIT $limit;";
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$limit", messages);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(ReadStackRow(reader));
            }
        }

        var people = new List<StackSender>();
        var total = 0;
        await using (var command = StackCommand(connection, query))
        {
            command.CommandText += """
                 SELECT sender, MAX(NULLIF(TRIM(from_name), '')), COUNT(*), SUM(unread), MIN(date_utc), MAX(date_utc), COUNT(*) OVER ()
                FROM s WHERE k = $key AND sender IS NOT NULL GROUP BY sender ORDER BY MAX(date_utc) DESC, sender LIMIT $limit;
                """;
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$limit", senders);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                people.Add(ReadSender(reader, 0));
                total = reader.GetInt32(6);
            }
        }

        var accounts = new List<AccountId>();
        await using (var command = StackCommand(connection, query))
        {
            command.CommandText += " SELECT account_id FROM s WHERE k = $key GROUP BY account_id ORDER BY MAX(date_utc) DESC;";
            command.Parameters.AddWithValue("$key", key);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                accounts.Add(new AccountId(Guid.ParseExact(reader.GetString(0), "N")));
            }
        }

        return new StackDetails(rows, people, total) { Accounts = accounts };
    }, cancellationToken);

    public Task<IReadOnlyList<StackTarget>> GetStackTargetsAsync(StackQuery query, string key, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Folders.Count == 0)
        {
            return (IReadOnlyList<StackTarget>)[];
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = StackCommand(connection, query);
        command.CommandText += " SELECT id, folder_id, account_id, flags, sender FROM s WHERE k = $key ORDER BY date_utc DESC, id DESC;";
        command.Parameters.AddWithValue("$key", key);
        var targets = new List<StackTarget>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            targets.Add(new StackTarget(
                new AccountId(Guid.ParseExact(reader.GetString(2), "N")),
                new MessageKey(reader.GetInt64(0)),
                new FolderId(reader.GetInt64(1)),
                (MessageMarks)reader.GetInt64(3))
            {
                Sender = reader.IsDBNull(4) ? null : reader.GetString(4),
            });
        }

        return (IReadOnlyList<StackTarget>)targets;
    }, cancellationToken);

    public Task<StackCoverage> GetStackCoverageAsync(IReadOnlyList<FolderId> folderIds, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        if (folderIds.Count == 0)
        {
            return new StackCoverage(0, 0);
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT COUNT(*), COALESCE(SUM(CASE WHEN m.mail_kind = {(int)MailKind.Unknown} THEN 1 ELSE 0 END), 0)
            FROM messages m JOIN folders f ON f.id = m.folder_id WHERE {StackScope(command, folderIds)};
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? new StackCoverage(reader.GetInt32(0), reader.GetInt32(1)) : new StackCoverage(0, 0);
    }, cancellationToken);

    /// <summary>Column of a message's stack in "s": after its own columns, its kind, its list and its account; its sender and three marks follow.</summary>
    private const int StackKeyColumn = MessageColumnCount + 3;

    /// <summary>The messages of the Stacks page, which the snoozed ones and the results of a server search are not part of.</summary>
    private static string StackScope(SqliteCommand command, IReadOnlyList<FolderId> folderIds)
    {
        var names = folderIds.Select((_, i) => "$f" + i.ToString(CultureInfo.InvariantCulture)).ToList();
        for (var i = 0; i < names.Count; i++)
        {
            command.Parameters.AddWithValue(names[i], folderIds[i].Value);
        }

        return $"""
            m.folder_id IN ({string.Join(", ", names)}) AND m.uid_validity = f.uid_validity AND m.outside_window = 0
              AND NOT EXISTS (SELECT 1 FROM snoozes z WHERE z.message_id = m.id)
            """;
    }

    /// <summary>
    /// A command that starts with "s": the messages a query reads, each with its stack (k), its sender as stacks
    /// compare it, and what the totals add up. The caller appends what it selects from it.
    /// </summary>
    private static SqliteCommand StackCommand(SqliteConnection connection, StackQuery query)
    {
        var grouping = query.Grouping;
        var addresses = query.AccountAddresses;
        connection.CreateFunction<string?, string?, long, string?, string, long, string?>(
            "stack_key",
            (from, to, kind, list, account, attachments) => MessageStacks.KeyOf(
                grouping,
                from,
                grouping == StackGrouping.Address && to is not null ? ReadAddresses(to).Select(a => a.Address) : [],
                Enum.IsDefined((MailKind)kind) ? (MailKind)kind : MailKind.Unknown,
                list,
                new AccountId(Guid.ParseExact(account, "N")),
                attachments != 0,
                addresses),
            isDeterministic: true);
        connection.CreateFunction<string?, string?>("stack_sender", MessageStacks.SenderOf, isDeterministic: true);

        var command = connection.CreateCommand();
        var filters = string.Empty;
        if (query.Since is { } since)
        {
            filters += " AND m.date_utc >= $since";
            command.Parameters.AddWithValue("$since", since.ToUnixTimeSeconds());
        }

        if (query.UnreadOnly)
        {
            filters += $" AND (m.flags & {(int)MessageMarks.Seen}) = 0";
        }

        command.CommandText = $"""
            WITH s AS (
              SELECT {QualifiedMessageColumns}, m.mail_kind, m.list_id, f.account_id,
                stack_key(m.from_address, m.to_json, m.mail_kind, m.list_id, f.account_id, m.has_attachments) AS k,
                stack_sender(m.from_address) AS sender,
                (m.flags & {(int)MessageMarks.Seen}) = 0 AS unread,
                (m.flags & {(int)MessageMarks.Answered}) != 0 AS answered,
                m.mail_kind IN ({(int)MailKind.Newsletter}, {(int)MailKind.MailingList}) AS bulk
              FROM messages m JOIN folders f ON f.id = m.folder_id
              WHERE {StackScope(command, query.Folders)}{filters}
            )
            """;
        return command;
    }

    private static StackRow ReadStackRow(SqliteDataReader reader)
    {
        var kind = (MailKind)reader.GetInt64(MessageColumnCount);
        return new StackRow(
            ReadMessage(reader),
            new AccountId(Guid.ParseExact(reader.GetString(MessageColumnCount + 2), "N")),
            Enum.IsDefined(kind) ? kind : MailKind.Unknown,
            reader.IsDBNull(MessageColumnCount + 1) ? null : reader.GetString(MessageColumnCount + 1));
    }

    /// <summary>A sender read from: address, name, messages, unread, first and last date, starting at a column.</summary>
    private static StackSender ReadSender(SqliteDataReader reader, int column) => new(
        reader.GetString(column),
        reader.IsDBNull(column + 1) ? null : reader.GetString(column + 1),
        reader.GetInt32(column + 2),
        reader.GetInt32(column + 3),
        DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(column + 4)),
        DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(column + 5)));

    /// <summary>
    /// Grouped by address: for each address, the sender who first wrote to it, how many senders it has, and how
    /// many of them began more than a day after the first.
    /// </summary>
    private static async Task<Dictionary<string, AddressExposure>> ReadExposuresAsync(SqliteConnection connection, StackQuery query, CancellationToken cancellationToken)
    {
        await using var command = StackCommand(connection, query);
        command.CommandText += $"""
            , p AS (
              SELECT k, sender, MAX(NULLIF(TRIM(from_name), '')) AS name, COUNT(*) AS n, SUM(unread) AS unread, MIN(date_utc) AS first, MAX(date_utc) AS last
              FROM s WHERE k IS NOT NULL AND sender IS NOT NULL GROUP BY k, sender
            ), q AS (
              SELECT p.*, MIN(first) OVER (PARTITION BY k) AS start, COUNT(*) OVER (PARTITION BY k) AS senders,
                ROW_NUMBER() OVER (PARTITION BY k ORDER BY first, sender) AS rn
              FROM p
            ), r AS (
              SELECT q.*, SUM(CASE WHEN first > start + {SecondsPerDay} THEN 1 ELSE 0 END) OVER (PARTITION BY k) AS later FROM q
            )
            SELECT k, sender, name, n, unread, first, last, senders, later FROM r WHERE rn = 1;
            """;
        var exposures = new Dictionary<string, AddressExposure>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var key = reader.GetString(0);
            if (MessageStacks.ExposureOf(key, ReadSender(reader, 1), reader.GetInt32(7), reader.GetInt32(8)) is { } exposure)
            {
                exposures[key] = exposure;
            }
        }

        return exposures;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Storage;

/// <summary>SQLite implementation of <see cref="IPendingOperationStore"/>.</summary>
public sealed class SqlitePendingOperationStore : IPendingOperationStore
{
    private const int StatePending = 0;
    private const int StateFailed = 1;

    private readonly SqliteDatabase _database;

    public SqlitePendingOperationStore(SqliteDatabase database) => _database = database;

    public Task<long> EnqueueAsync(PendingOperation operation, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(operation);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO pending_operations (account_id, kind, folder_path, uid_validity, uids, add_flags, remove_flags, target_path, payload, created_at)
            VALUES ($account, $kind, $folder, $validity, $uids, $add, $remove, $target, $payload, $created);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$account", operation.AccountId.ToString());
        command.Parameters.AddWithValue("$kind", (int)operation.Kind);
        command.Parameters.AddWithValue("$folder", operation.FolderPath);
        command.Parameters.AddWithValue("$validity", (long)operation.UidValidity);
        command.Parameters.AddWithValue("$uids", string.Join(',', operation.Uids));
        command.Parameters.AddWithValue("$add", (int)operation.AddFlags);
        command.Parameters.AddWithValue("$remove", (int)operation.RemoveFlags);
        command.Parameters.AddWithValue("$target", (object?)operation.TargetPath ?? DBNull.Value);
        command.Parameters.Add("$payload", SqliteType.Blob).Value = (object?)operation.Payload ?? DBNull.Value;
        command.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }, cancellationToken);

    public Task<IReadOnlyList<PendingOperation>> GetPendingAsync(AccountId accountId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, kind, folder_path, uid_validity, uids, add_flags, remove_flags, target_path, payload, attempts
            FROM pending_operations WHERE account_id = $account AND state = $pending ORDER BY id;
            """;
        command.Parameters.AddWithValue("$account", accountId.ToString());
        command.Parameters.AddWithValue("$pending", StatePending);
        var result = new List<PendingOperation>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PendingOperation(
                reader.GetInt64(0),
                accountId,
                (OperationKind)reader.GetInt32(1),
                reader.GetString(2),
                (uint)reader.GetInt64(3),
                [.. reader.GetString(4).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(u => uint.Parse(u, CultureInfo.InvariantCulture))],
                (MessageMarks)reader.GetInt32(5),
                (MessageMarks)reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : (byte[])reader.GetValue(8),
                reader.GetInt32(9)));
        }

        return (IReadOnlyList<PendingOperation>)result;
    }, cancellationToken);

    public Task CompleteAsync(long id, CancellationToken cancellationToken) =>
        ExecuteAsync("DELETE FROM pending_operations WHERE id = $id;", cancellationToken, ("$id", id));

    public Task RecordFailureAsync(long id, string reason, bool giveUp, CancellationToken cancellationToken) =>
        ExecuteAsync(
            "UPDATE pending_operations SET attempts = attempts + 1, last_error = $reason, state = $state WHERE id = $id;",
            cancellationToken,
            ("$id", id),
            ("$reason", reason),
            ("$state", giveUp ? StateFailed : StatePending));

    public Task<int> CountPendingAsync(AccountId accountId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pending_operations WHERE account_id = $account AND state = $pending;";
        command.Parameters.AddWithValue("$account", accountId.ToString());
        command.Parameters.AddWithValue("$pending", StatePending);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }, cancellationToken);

    private Task ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Storage;

/// <summary>SQLite implementation of <see cref="IUnsubscribeQueueStore"/> (table <c>unsubscribe_queue</c>).</summary>
public sealed class SqliteUnsubscribeQueueStore : IUnsubscribeQueueStore
{
    private const string Columns = "id, batch, account_id, sender, title, list_unsubscribe, one_click, mail_subject, unsubscribe_step, delete_step, attempts, trashed, created_at";

    private readonly SqliteDatabase _database;

    public SqliteUnsubscribeQueueStore(SqliteDatabase database) => _database = database;

    public Task AddAsync(IReadOnlyList<UnsubscribeJob> jobs, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(jobs);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        foreach (var job in jobs)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO unsubscribe_queue (batch, account_id, sender, title, list_unsubscribe, one_click, mail_subject, unsubscribe_step, delete_step, attempts, trashed, created_at)
                VALUES ($batch, $account, $sender, $title, $list, $oneClick, $subject, $unsubscribe, $delete, $attempts, $trashed, $created);
                """;
            command.Parameters.AddWithValue("$batch", job.Batch.ToString("N"));
            command.Parameters.AddWithValue("$account", job.AccountId.ToString());
            command.Parameters.AddWithValue("$sender", job.Sender);
            command.Parameters.AddWithValue("$title", job.Title);
            command.Parameters.AddWithValue("$list", (object?)job.ListUnsubscribe ?? DBNull.Value);
            command.Parameters.AddWithValue("$oneClick", job.OneClick ? 1 : 0);
            command.Parameters.AddWithValue("$subject", job.MailSubject);
            command.Parameters.AddWithValue("$unsubscribe", (int)job.Unsubscribe);
            command.Parameters.AddWithValue("$delete", (int)job.Delete);
            command.Parameters.AddWithValue("$attempts", job.Attempts);
            command.Parameters.AddWithValue("$trashed", job.Trashed);
            command.Parameters.AddWithValue("$created", job.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<UnsubscribeJob>> ListAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<UnsubscribeJob>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM unsubscribe_queue ORDER BY id;";
        var result = new List<UnsubscribeJob>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(Read(reader));
        }

        return result;
    }, cancellationToken);

    public Task UpdateAsync(UnsubscribeJob job, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(job);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE unsubscribe_queue SET unsubscribe_step = $unsubscribe, delete_step = $delete, attempts = $attempts, trashed = $trashed WHERE id = $id;";
        command.Parameters.AddWithValue("$id", job.Id);
        command.Parameters.AddWithValue("$unsubscribe", (int)job.Unsubscribe);
        command.Parameters.AddWithValue("$delete", (int)job.Delete);
        command.Parameters.AddWithValue("$attempts", job.Attempts);
        command.Parameters.AddWithValue("$trashed", job.Trashed);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    public Task RemoveBatchAsync(Guid batch, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM unsubscribe_queue WHERE batch = $batch;";
        command.Parameters.AddWithValue("$batch", batch.ToString("N"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    private static UnsubscribeJob Read(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        Guid.ParseExact(reader.GetString(1), "N"),
        new AccountId(Guid.ParseExact(reader.GetString(2), "N")),
        reader.GetString(3),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetInt32(6) != 0,
        reader.GetString(7),
        (QueueStep)reader.GetInt32(8),
        (QueueStep)reader.GetInt32(9),
        reader.GetInt32(10),
        DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
    {
        Trashed = reader.GetInt32(11),
    };
}

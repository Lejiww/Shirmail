// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Shirmail.Application.Mail;

namespace Shirmail.Infrastructure.Storage;

/// <summary>SQLite implementation of <see cref="ISenderListStore"/> (table <c>sender_rules</c>).</summary>
public sealed class SqliteSenderListStore : ISenderListStore
{
    private readonly SqliteDatabase _database;

    public SqliteSenderListStore(SqliteDatabase database) => _database = database;

    public Task<IReadOnlyList<SenderRule>> ListAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<SenderRule>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, pattern, kind, added_at FROM sender_rules ORDER BY pattern;";
        var result = new List<SenderRule>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(Read(reader));
        }

        return result;
    }, cancellationToken);

    public Task<SenderRule> SaveAsync(string pattern, SenderListKind kind, DateTimeOffset addedAt, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sender_rules (pattern, kind, added_at) VALUES ($pattern, $kind, $added)
            ON CONFLICT(pattern) DO UPDATE SET kind = excluded.kind, added_at = excluded.added_at;
            SELECT id, pattern, kind, added_at FROM sender_rules WHERE pattern = $pattern;
            """;
        command.Parameters.AddWithValue("$pattern", pattern);
        command.Parameters.AddWithValue("$kind", (int)kind);
        command.Parameters.AddWithValue("$added", addedAt.ToString("O", CultureInfo.InvariantCulture));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("The sender rule was not saved.");
        }

        return Read(reader);
    }, cancellationToken);

    public Task RemoveAsync(long id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM sender_rules WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    private static SenderRule Read(Microsoft.Data.Sqlite.SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        (SenderListKind)reader.GetInt32(2),
        DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
}

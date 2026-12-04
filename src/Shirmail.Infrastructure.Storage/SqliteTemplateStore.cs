// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Compose;

namespace Shirmail.Infrastructure.Storage;

/// <summary>SQLite implementation of <see cref="ITemplateStore"/> (table <c>templates</c>).</summary>
public sealed class SqliteTemplateStore : ITemplateStore
{
    private readonly SqliteDatabase _database;

    public SqliteTemplateStore(SqliteDatabase database) => _database = database;

    public Task<IReadOnlyList<MessageTemplate>> ListAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<MessageTemplate>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, subject, body, position, updated_at, html_body FROM templates ORDER BY position, id;";
        var result = new List<MessageTemplate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new MessageTemplate(
                new TemplateId(reader.GetInt64(0)),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
            {
                HtmlBody = reader.IsDBNull(6) ? null : reader.GetString(6),
            });
        }

        return result;
    }, cancellationToken);

    public Task<MessageTemplate> SaveAsync(MessageTemplate item, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(item);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = item.IsNew
            ? """
              INSERT INTO templates (name, subject, body, html_body, position, updated_at)
              VALUES ($name, $subject, $body, $html, (SELECT COALESCE(MAX(position), -1) + 1 FROM templates), $updated);
              SELECT id, position FROM templates WHERE id = last_insert_rowid();
              """
            : """
              UPDATE templates SET name = $name, subject = $subject, body = $body, html_body = $html, updated_at = $updated WHERE id = $id;
              SELECT id, position FROM templates WHERE id = $id;
              """;
        command.Parameters.AddWithValue("$id", item.Id.Value);
        command.Parameters.AddWithValue("$name", item.Name);
        command.Parameters.AddWithValue("$subject", item.Subject);
        command.Parameters.AddWithValue("$body", item.Body);
        command.Parameters.AddWithValue("$html", (object?)item.HtmlBody ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated", item.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("The template to update no longer exists.");
        }

        return item with { Id = new TemplateId(reader.GetInt64(0)), Position = reader.GetInt32(1) };
    }, cancellationToken);

    public Task DeleteAsync(TemplateId id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM templates WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    public Task ReorderAsync(IReadOnlyList<TemplateId> order, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(order);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        for (var i = 0; i < order.Count; i++)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE templates SET position = $position WHERE id = $id;";
            command.Parameters.AddWithValue("$position", i);
            command.Parameters.AddWithValue("$id", order[i].Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);
}

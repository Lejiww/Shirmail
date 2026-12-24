// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Compose;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Storage;

/// <summary>SQLite implementation of <see cref="IDraftStore"/>; a draft and its attachments are saved atomically.</summary>
public sealed class SqliteDraftStore : IDraftStore
{
    private readonly SqliteDatabase _database;

    public SqliteDraftStore(SqliteDatabase database) => _database = database;

    public Task<Draft> SaveAsync(Draft draft, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(draft);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE drafts SET account_id = $account, to_text = $to, cc_text = $cc, bcc_text = $bcc, subject = $subject, body = $body,
                in_reply_to = $irt, references_json = $refs, replied_message = $replied, updated_at = $updated, html_body = $html, scheduled_at = $scheduled,
                smime_sign = $sign, smime_encrypt = $encrypt, quotes_encrypted = $quotesEncrypted
            WHERE id = $id
            RETURNING id;
            """;
        command.Parameters.AddWithValue("$id", draft.Id.Value);
        command.Parameters.AddWithValue("$account", draft.AccountId.ToString());
        command.Parameters.AddWithValue("$to", draft.To);
        command.Parameters.AddWithValue("$cc", draft.Cc);
        command.Parameters.AddWithValue("$bcc", draft.Bcc);
        command.Parameters.AddWithValue("$subject", draft.Subject);
        command.Parameters.AddWithValue("$body", draft.Body);
        command.Parameters.AddWithValue("$html", (object?)draft.HtmlBody ?? DBNull.Value);
        command.Parameters.AddWithValue("$mid", draft.MessageId);
        command.Parameters.AddWithValue("$irt", (object?)draft.InReplyTo ?? DBNull.Value);
        command.Parameters.AddWithValue("$refs", JsonSerializer.Serialize(draft.References));
        command.Parameters.AddWithValue("$replied", draft.RepliedMessage is { } key ? key.Value : DBNull.Value);
        command.Parameters.AddWithValue("$updated", draft.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$scheduled", draft.ScheduledAt is { } at ? at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("$sign", draft.Smime is { } sign ? (sign.Sign ? 1 : 0) : DBNull.Value);
        command.Parameters.AddWithValue("$encrypt", draft.Smime is { } encrypt ? (encrypt.Encrypt ? 1 : 0) : DBNull.Value);
        command.Parameters.AddWithValue("$quotesEncrypted", draft.QuotesEncrypted ? 1 : 0);

        // A draft that is new, or no longer there (sent or deleted meanwhile), is inserted: what was written is kept.
        var updated = draft.IsNew ? null : await command.ExecuteScalarAsync(cancellationToken);
        if (updated is null)
        {
            command.CommandText = """
                INSERT INTO drafts (account_id, to_text, cc_text, bcc_text, subject, body, message_id, in_reply_to, references_json, replied_message, updated_at, html_body, scheduled_at, smime_sign, smime_encrypt, quotes_encrypted)
                VALUES ($account, $to, $cc, $bcc, $subject, $body, $mid, $irt, $refs, $replied, $updated, $html, $scheduled, $sign, $encrypt, $quotesEncrypted)
                RETURNING id;
                """;
            updated = await command.ExecuteScalarAsync(cancellationToken);
        }

        var id = Convert.ToInt64(updated, CultureInfo.InvariantCulture);

        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM draft_attachments WHERE draft_id = $id;";
            delete.Parameters.AddWithValue("$id", id);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO draft_attachments (draft_id, position, file_name, content_type, content) VALUES ($draft, $position, $name, $type, $content);";
        var position = insert.Parameters.AddWithValue("$position", 0);
        var name = insert.Parameters.AddWithValue("$name", string.Empty);
        var type = insert.Parameters.AddWithValue("$type", string.Empty);
        var content = insert.Parameters.Add("$content", SqliteType.Blob);
        insert.Parameters.AddWithValue("$draft", id);
        for (var i = 0; i < draft.Attachments.Count; i++)
        {
            var attachment = draft.Attachments[i];
            position.Value = i;
            name.Value = attachment.FileName;
            type.Value = attachment.ContentType;
            content.Value = attachment.Content;
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return draft with { Id = new DraftId(id) };
    }, cancellationToken);

    public Task<Draft?> GetAsync(DraftId id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        return (await ReadAsync(connection, "WHERE id = $key", id.Value, cancellationToken)).FirstOrDefault();
    }, cancellationToken);

    public Task<IReadOnlyList<Draft>> ListAsync(AccountId accountId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        return await ReadAsync(connection, "WHERE account_id = $key", accountId.ToString(), cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<Draft>> ListDueAsync(AccountId accountId, DateTimeOffset now, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        // scheduled_at is an ISO 8601 instant in UTC: compared as text.
        var drafts = await ReadAsync(
            connection,
            "WHERE account_id = $key AND scheduled_at IS NOT NULL AND scheduled_at <= $now",
            accountId.ToString(),
            cancellationToken,
            ("$now", now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
        return (IReadOnlyList<Draft>)[.. drafts.OrderBy(d => d.ScheduledAt).ThenBy(d => d.Id.Value)];
    }, cancellationToken);

    public Task<DateTimeOffset?> GetNextScheduledAsync(CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MIN(scheduled_at) FROM drafts WHERE scheduled_at IS NOT NULL;";
        return await command.ExecuteScalarAsync(cancellationToken) is string next
            ? DateTimeOffset.Parse(next, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
            : (DateTimeOffset?)null;
    }, cancellationToken);

    public Task DeleteAsync(DraftId id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM drafts WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    private static async Task<IReadOnlyList<Draft>> ReadAsync(SqliteConnection connection, string where, object key, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        var drafts = new List<Draft>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                SELECT id, account_id, to_text, cc_text, bcc_text, subject, body, message_id, in_reply_to, references_json, replied_message, updated_at, html_body, scheduled_at,
                       smime_sign, smime_encrypt, quotes_encrypted
                FROM drafts {where} ORDER BY updated_at DESC, id DESC;
                """;
            command.Parameters.AddWithValue("$key", key);
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                drafts.Add(new Draft(
                    new DraftId(reader.GetInt64(0)),
                    new AccountId(Guid.ParseExact(reader.GetString(1), "N")),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    [],
                    reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    JsonSerializer.Deserialize<List<string>>(reader.GetString(9)) ?? [],
                    reader.IsDBNull(10) ? null : new MessageKey(reader.GetInt64(10)),
                    DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
                {
                    HtmlBody = reader.IsDBNull(12) ? null : reader.GetString(12),
                    ScheduledAt = reader.IsDBNull(13) ? null : DateTimeOffset.Parse(reader.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    Smime = reader.IsDBNull(14) || reader.IsDBNull(15) ? null : new SmimeChoice(reader.GetInt32(14) != 0, reader.GetInt32(15) != 0),
                    QuotesEncrypted = reader.GetInt32(16) != 0,
                });
            }
        }

        if (drafts.Count == 0)
        {
            return drafts;
        }

        // The attachments of every draft read, in one query.
        var attachments = new Dictionary<long, List<DraftAttachment>>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                SELECT draft_id, file_name, content_type, content FROM draft_attachments
                WHERE draft_id IN (SELECT id FROM drafts {where}) ORDER BY draft_id, position;
                """;
            command.Parameters.AddWithValue("$key", key);
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var draftId = reader.GetInt64(0);
                if (!attachments.TryGetValue(draftId, out var list))
                {
                    attachments[draftId] = list = [];
                }

                list.Add(new DraftAttachment(reader.GetString(1), reader.GetString(2), (byte[])reader.GetValue(3)));
            }
        }

        for (var i = 0; i < drafts.Count; i++)
        {
            drafts[i] = drafts[i] with { Attachments = attachments.GetValueOrDefault(drafts[i].Id.Value) ?? [] };
        }

        return drafts;
    }
}

/// <summary>SQLite implementation of <see cref="IOutboxStore"/>.</summary>
public sealed class SqliteOutboxStore : IOutboxStore
{
    private const string Columns =
        "id, account_id, message_id, subject, recipients_text, envelope_from, envelope_recipients, transport_mime, archive_mime, replied_message, state, attempts, last_error, created_at, not_before";

    private readonly SqliteDatabase _database;

    public SqliteOutboxStore(SqliteDatabase database) => _database = database;

    public Task<OutboxItem> AddAsync(OutboxItem item, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(item);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO outbox (account_id, message_id, subject, recipients_text, envelope_from, envelope_recipients, transport_mime, archive_mime, replied_message, state, attempts, created_at, not_before)
            VALUES ($account, $mid, $subject, $recipients, $from, $to, $transport, $archive, $replied, $state, 0, $created, $notBefore)
            ON CONFLICT (message_id) DO UPDATE SET state = outbox.state
            RETURNING id;
            """;
        command.Parameters.AddWithValue("$account", item.AccountId.ToString());
        command.Parameters.AddWithValue("$mid", item.MessageId);
        command.Parameters.AddWithValue("$subject", item.Subject);
        command.Parameters.AddWithValue("$recipients", item.RecipientsText);
        command.Parameters.AddWithValue("$from", item.EnvelopeFrom);
        command.Parameters.AddWithValue("$to", JsonSerializer.Serialize(item.EnvelopeRecipients));
        command.Parameters.Add("$transport", SqliteType.Blob).Value = item.TransportMime;
        command.Parameters.Add("$archive", SqliteType.Blob).Value = item.ArchiveMime;
        command.Parameters.AddWithValue("$replied", item.RepliedMessage is { } key ? key.Value : DBNull.Value);
        command.Parameters.AddWithValue("$state", (int)item.State);
        command.Parameters.AddWithValue("$created", item.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$notBefore", item.NotBefore is { } notBefore ? notBefore.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
        var id = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        return item with { Id = id };
    }, cancellationToken);

    public Task<IReadOnlyList<OutboxItem>> ListAsync(AccountId accountId, CancellationToken cancellationToken) =>
        QueryAsync($"SELECT {Columns} FROM outbox WHERE account_id = $key ORDER BY id;", accountId.ToString(), cancellationToken);

    public async Task<OutboxItem?> GetAsync(long id, CancellationToken cancellationToken) =>
        (await QueryAsync($"SELECT {Columns} FROM outbox WHERE id = $key;", id, cancellationToken)).FirstOrDefault();

    public Task SetStateAsync(long id, OutboxState state, int attempts, string? lastError, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE outbox SET state = $state, attempts = $attempts, last_error = $error WHERE id = $id;";
        command.Parameters.AddWithValue("$state", (int)state);
        command.Parameters.AddWithValue("$attempts", attempts);
        command.Parameters.AddWithValue("$error", (object?)lastError ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    public Task<bool> TryClaimAsync(long id, int attempts, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE outbox SET state = $sending, attempts = $attempts, last_error = NULL WHERE id = $id AND state = $queued;";
        command.Parameters.AddWithValue("$sending", (int)OutboxState.Sending);
        command.Parameters.AddWithValue("$queued", (int)OutboxState.Queued);
        command.Parameters.AddWithValue("$attempts", attempts);
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }, cancellationToken);

    public Task<bool> TryWithdrawAsync(long id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM outbox WHERE id = $id AND state = $queued;";
        command.Parameters.AddWithValue("$queued", (int)OutboxState.Queued);
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }, cancellationToken);

    public Task<bool> TryRequeueAsync(long id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE outbox SET state = $queued, attempts = 0, last_error = NULL WHERE id = $id AND state IN ($failed, $uncertain);";
        command.Parameters.AddWithValue("$queued", (int)OutboxState.Queued);
        command.Parameters.AddWithValue("$failed", (int)OutboxState.Failed);
        command.Parameters.AddWithValue("$uncertain", (int)OutboxState.Uncertain);
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }, cancellationToken);

    public Task DeleteAsync(long id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM outbox WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    public Task<int> RecoverInterruptedAsync(CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE outbox SET state = $uncertain, last_error = 'Interrupted' WHERE state = $sending;";
        command.Parameters.AddWithValue("$uncertain", (int)OutboxState.Uncertain);
        command.Parameters.AddWithValue("$sending", (int)OutboxState.Sending);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    private Task<IReadOnlyList<OutboxItem>> QueryAsync(string sql, object key, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$key", key);
        var result = new List<OutboxItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new OutboxItem(
                reader.GetInt64(0),
                new AccountId(Guid.ParseExact(reader.GetString(1), "N")),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                JsonSerializer.Deserialize<List<string>>(reader.GetString(6)) ?? [],
                (byte[])reader.GetValue(7),
                (byte[])reader.GetValue(8),
                reader.IsDBNull(9) ? null : new MessageKey(reader.GetInt64(9)),
                (OutboxState)reader.GetInt32(10),
                reader.GetInt32(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                DateTimeOffset.Parse(reader.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
            {
                NotBefore = reader.IsDBNull(14) ? null : DateTimeOffset.Parse(reader.GetString(14), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            });
        }

        return (IReadOnlyList<OutboxItem>)result;
    }, cancellationToken);
}

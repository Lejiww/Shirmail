// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Shirmail.Application.Mail;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Infrastructure.Storage;

public sealed partial class SqliteMailStore
{
    public Task<IReadOnlyList<StackRow>> GetStackRowsAsync(IReadOnlyList<FolderId> folderIds, int limit, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        if (folderIds.Count == 0)
        {
            return (IReadOnlyList<StackRow>)[];
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var names = folderIds.Select((_, i) => "$f" + i.ToString(CultureInfo.InvariantCulture)).ToList();
        command.CommandText = $"""
            SELECT {QualifiedMessageColumns}, m.mail_kind, m.list_id, f.account_id FROM messages m JOIN folders f ON f.id = m.folder_id
            WHERE m.folder_id IN ({string.Join(", ", names)}) AND m.uid_validity = f.uid_validity AND m.outside_window = 0
              AND NOT EXISTS (SELECT 1 FROM snoozes z WHERE z.message_id = m.id)
            ORDER BY m.date_utc DESC, m.id DESC LIMIT $limit;
            """;
        for (var i = 0; i < names.Count; i++)
        {
            command.Parameters.AddWithValue(names[i], folderIds[i].Value);
        }

        command.Parameters.AddWithValue("$limit", limit);
        var rows = new List<StackRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var kind = (MailKind)reader.GetInt64(MessageColumnCount);
            rows.Add(new StackRow(
                ReadMessage(reader),
                new AccountId(Guid.ParseExact(reader.GetString(MessageColumnCount + 2), "N")),
                Enum.IsDefined(kind) ? kind : MailKind.Unknown,
                reader.IsDBNull(MessageColumnCount + 1) ? null : reader.GetString(MessageColumnCount + 1)));
        }

        return (IReadOnlyList<StackRow>)rows;
    }, cancellationToken);
}

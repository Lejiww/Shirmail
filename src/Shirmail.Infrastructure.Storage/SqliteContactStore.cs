// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Contacts;
using Shirmail.Domain.Contacts;

namespace Shirmail.Infrastructure.Storage;

/// <summary>SQLite implementation of <see cref="IContactStore"/> (table <c>contacts</c>).</summary>
public sealed class SqliteContactStore : IContactStore
{
    private const string Columns = "id, email, name, company, phone, notes, updated_at";

    private readonly SqliteDatabase _database;

    public SqliteContactStore(SqliteDatabase database) => _database = database;

    public Task<Contact?> FindAsync(string email, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM contacts WHERE email = $email COLLATE NOCASE;";
        command.Parameters.AddWithValue("$email", email);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }, cancellationToken);

    public Task<IReadOnlyList<Contact>> ListAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<Contact>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM contacts ORDER BY CASE name WHEN '' THEN email ELSE name END COLLATE NOCASE;";
        var result = new List<Contact>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(Read(reader));
        }

        return result;
    }, cancellationToken);

    public Task<Contact> SaveAsync(Contact contact, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(contact);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = contact.Id == 0
            ? $"""
              INSERT INTO contacts (email, name, company, phone, notes, updated_at) VALUES ($email, $name, $company, $phone, $notes, $updated);
              SELECT {Columns} FROM contacts WHERE id = last_insert_rowid();
              """
            : $"""
              UPDATE contacts SET email = $email, name = $name, company = $company, phone = $phone, notes = $notes, updated_at = $updated WHERE id = $id;
              SELECT {Columns} FROM contacts WHERE id = $id;
              """;
        command.Parameters.AddWithValue("$id", contact.Id);
        command.Parameters.AddWithValue("$email", contact.Email);
        command.Parameters.AddWithValue("$name", contact.Name);
        command.Parameters.AddWithValue("$company", contact.Company);
        command.Parameters.AddWithValue("$phone", contact.Phone);
        command.Parameters.AddWithValue("$notes", contact.Notes);
        command.Parameters.AddWithValue("$updated", contact.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("The contact was not saved.");
        }

        return Read(reader);
    }, cancellationToken);

    public Task DeleteAsync(long id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM contacts WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    private static Contact Read(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
}

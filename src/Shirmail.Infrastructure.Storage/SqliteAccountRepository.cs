// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Storage;

/// <summary>SQLite implementation of <see cref="IAccountRepository"/>.</summary>
public sealed class SqliteAccountRepository : IAccountRepository
{
    private const string Columns =
        "id, display_name, email, user_name, imap_host, imap_port, imap_security, imap_pin, smtp_host, smtp_port, smtp_security, smtp_pin, created_at, save_sent_copy, oauth_provider, signature, signature_on_replies, color, sort_order, notify, menu_name, picture, gravatar, signature_html, notifications";

    private readonly SqliteDatabase _database;

    public SqliteAccountRepository(SqliteDatabase database) => _database = database;

    public Task<IReadOnlyList<Account>> ListAsync(CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // The user's order first, then the accounts never moved, in order of creation.
        command.CommandText = $"SELECT {Columns} FROM accounts ORDER BY sort_order IS NULL, sort_order, created_at, id;";
        var result = new List<Account>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(Read(reader));
        }

        return (IReadOnlyList<Account>)result;
    }, cancellationToken);

    public Task<Account?> GetAsync(AccountId id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM accounts WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }, cancellationToken);

    public Task AddAsync(Account account, CancellationToken cancellationToken) => WriteAsync(account, insert: true, cancellationToken);

    public Task UpdateAsync(Account account, CancellationToken cancellationToken) => WriteAsync(account, insert: false, cancellationToken);

    public Task DeleteAsync(AccountId id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM accounts WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    private Task WriteAsync(Account account, bool insert, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(account);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = insert
            ? $"INSERT INTO accounts ({Columns}) VALUES ($id, $name, $email, $user, $ih, $ip, $is, $ipin, $sh, $sp, $ss, $spin, $created, $sent, $oauth, $signature, $signatureOnReplies, $color, $sortOrder, $notify, $menuName, $picture, $gravatar, $signatureHtml, $notifications);"
            : """
              UPDATE accounts SET display_name = $name, email = $email, user_name = $user,
                  imap_host = $ih, imap_port = $ip, imap_security = $is, imap_pin = $ipin,
                  smtp_host = $sh, smtp_port = $sp, smtp_security = $ss, smtp_pin = $spin, save_sent_copy = $sent,
                  oauth_provider = $oauth, signature = $signature, signature_on_replies = $signatureOnReplies,
                  color = $color, sort_order = $sortOrder, notify = $notify, menu_name = $menuName, picture = $picture, gravatar = $gravatar, signature_html = $signatureHtml,
                  notifications = $notifications
              WHERE id = $id;
              """;
        command.Parameters.AddWithValue("$id", account.Id.ToString());
        command.Parameters.AddWithValue("$name", account.DisplayName);
        command.Parameters.AddWithValue("$email", account.EmailAddress);
        command.Parameters.AddWithValue("$user", account.UserName);
        command.Parameters.AddWithValue("$ih", account.Incoming.Host);
        command.Parameters.AddWithValue("$ip", account.Incoming.Port);
        command.Parameters.AddWithValue("$is", (int)account.Incoming.Security);
        command.Parameters.AddWithValue("$ipin", (object?)account.Incoming.PinnedCertificateSha256 ?? DBNull.Value);
        command.Parameters.AddWithValue("$sh", account.Outgoing.Host);
        command.Parameters.AddWithValue("$sp", account.Outgoing.Port);
        command.Parameters.AddWithValue("$ss", (int)account.Outgoing.Security);
        command.Parameters.AddWithValue("$spin", (object?)account.Outgoing.PinnedCertificateSha256 ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", account.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$sent", account.SaveSentCopy ? 1 : 0);
        command.Parameters.AddWithValue("$oauth", account.OAuthProvider is { } provider ? (int)provider : DBNull.Value);
        command.Parameters.AddWithValue("$signature", account.Signature);
        command.Parameters.AddWithValue("$signatureOnReplies", account.SignatureOnReplies ? 1 : 0);
        command.Parameters.AddWithValue("$color", account.ColorIndex is { } color ? color : DBNull.Value);
        command.Parameters.AddWithValue("$sortOrder", account.SortOrder is { } order ? order : DBNull.Value);
        command.Parameters.AddWithValue("$notify", account.NotifyNewMail ? 1 : 0);
        command.Parameters.AddWithValue("$menuName", account.MenuName);
        command.Parameters.AddWithValue("$picture", (int)account.Picture);
        command.Parameters.AddWithValue("$gravatar", account.UseGravatar ? 1 : 0);
        command.Parameters.AddWithValue("$signatureHtml", account.SignatureHtml);
        command.Parameters.AddWithValue("$notifications", (object?)AccountNotificationsJson.Write(account.Notifications) ?? DBNull.Value);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);
        if (!insert && rows == 0)
        {
            throw new InvalidOperationException("The account to update does not exist.");
        }
    }, cancellationToken);

    private static Account Read(SqliteDataReader reader) => new(
        new AccountId(Guid.ParseExact(reader.GetString(0), "N")),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        new ServerEndpoint(reader.GetString(4), reader.GetInt32(5), (TransportSecurity)reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetString(7)),
        new ServerEndpoint(reader.GetString(8), reader.GetInt32(9), (TransportSecurity)reader.GetInt32(10), reader.IsDBNull(11) ? null : reader.GetString(11)),
        DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
    {
        SaveSentCopy = reader.GetInt32(13) != 0,
        OAuthProvider = reader.IsDBNull(14) ? null : (OAuthProvider)reader.GetInt32(14),
        Signature = reader.GetString(15),
        SignatureOnReplies = reader.GetInt32(16) != 0,
        ColorIndex = reader.IsDBNull(17) ? null : reader.GetInt32(17),
        SortOrder = reader.IsDBNull(18) ? null : reader.GetInt32(18),
        NotifyNewMail = reader.GetInt32(19) != 0,
        MenuName = reader.GetString(20),
        Picture = Enum.IsDefined((AccountPictureKind)reader.GetInt32(21)) ? (AccountPictureKind)reader.GetInt32(21) : AccountPictureKind.AccountPhoto,
        UseGravatar = reader.GetInt32(22) != 0,
        SignatureHtml = reader.GetString(23),
        Notifications = reader.IsDBNull(24) ? null : AccountNotificationsJson.Read(reader.GetString(24)),
    };
}

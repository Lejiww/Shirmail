// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Shirmail.Domain.Accounts;
using Shirmail.Infrastructure.Storage;

namespace Shirmail.Infrastructure.Tests.Storage;

/// <summary>The local database encrypted by SQLite3 Multiple Ciphers, its key from the credential store.</summary>
public sealed class EncryptedDatabaseTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string OtherKey = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
    private const string Needle = "Needle-Confidential-Subject";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "shirmail-enc-" + Guid.NewGuid().ToString("N"));

    public EncryptedDatabaseTests() => Directory.CreateDirectory(_directory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DbPath => Path.Combine(_directory, "shirmail.db");

    private SqliteDatabase Open(string? key, bool withSource = true) =>
        new(DbPath, NullLogger<SqliteDatabase>.Instance, withSource ? _ => Task.FromResult(key) : null);

    private static Account NamedAccount() => Account.Create(
        new ManualAccountSettings(
            Needle,
            "ada@example.org",
            "ada",
            new ServerEndpoint("imap.example.org", 993, TransportSecurity.SslOnConnect),
            new ServerEndpoint("smtp.example.org", 587, TransportSecurity.StartTls)),
        DateTimeOffset.UtcNow);

    /// <summary>Every byte the database left on disk, journal files included.</summary>
    private string RawFiles()
    {
        SqliteConnection.ClearAllPools();
        var builder = new StringBuilder();
        foreach (var file in Directory.GetFiles(_directory, "shirmail.db*"))
        {
            builder.Append(Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        }

        return builder.ToString();
    }

    [Fact]
    public async Task A_new_database_is_created_encrypted_and_nothing_readable_reaches_the_disk()
    {
        var database = Open(Key);
        var accounts = new SqliteAccountRepository(database);
        await accounts.AddAsync(NamedAccount(), Ct);

        Assert.True(database.IsEncrypted);
        Assert.Equal(SqliteDatabase.LatestVersion, await database.GetSchemaVersionAsync(Ct));
        Assert.Equal(DatabaseFileState.Encrypted, SqliteDatabase.Inspect(DbPath));
        var raw = RawFiles();
        Assert.DoesNotContain(Needle, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("SQLite format 3", raw, StringComparison.Ordinal);

        // Opened again with the same key, everything is there.
        var reopened = new SqliteAccountRepository(Open(Key));
        Assert.Equal(Needle, Assert.Single(await reopened.ListAsync(Ct)).DisplayName);
    }

    [Fact]
    public async Task An_existing_plain_database_is_encrypted_in_place_with_its_data()
    {
        var plain = Open(key: null, withSource: false);
        await new SqliteAccountRepository(plain).AddAsync(NamedAccount(), Ct);
        Assert.False(plain.IsEncrypted);
        Assert.Equal(DatabaseFileState.Plain, SqliteDatabase.Inspect(DbPath));
        Assert.Contains(Needle, RawFiles(), StringComparison.Ordinal);

        var encrypted = Open(Key);
        var accounts = await new SqliteAccountRepository(encrypted).ListAsync(Ct);

        Assert.True(encrypted.IsEncrypted);
        Assert.Equal(Needle, Assert.Single(accounts).DisplayName);
        Assert.Equal(DatabaseFileState.Encrypted, SqliteDatabase.Inspect(DbPath));
        Assert.DoesNotContain(Needle, RawFiles(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Full_text_search_works_on_the_encrypted_database()
    {
        var database = Open(Key);
        await using var connection = await database.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE VIRTUAL TABLE probe USING fts5(body);
            INSERT INTO probe(body) VALUES ('the quarterly invoice is attached');
            SELECT count(*) FROM probe WHERE probe MATCH 'invoice';
            """;
        Assert.Equal(1L, await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task A_database_the_key_cannot_read_is_set_aside_never_deleted()
    {
        await new SqliteAccountRepository(Open(OtherKey)).AddAsync(NamedAccount(), Ct);
        SqliteConnection.ClearAllPools();

        var database = Open(Key);
        Assert.Empty(await new SqliteAccountRepository(database).ListAsync(Ct));

        Assert.True(database.IsEncrypted);
        var setAside = Assert.Single(Directory.GetFiles(_directory, "shirmail.db.unreadable-*"), f => !f.EndsWith("-wal", StringComparison.Ordinal) && !f.EndsWith("-shm", StringComparison.Ordinal));
        SqliteConnection.ClearAllPools();
        await using var old = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = setAside, Password = OtherKey, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await old.OpenAsync(Ct);
        await using var count = old.CreateCommand();
        count.CommandText = "SELECT count(*) FROM accounts;";
        Assert.Equal(1L, await count.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Without_a_key_a_plain_database_stays_plain_and_an_encrypted_one_does_not_open()
    {
        var plain = Open(key: null);
        await new SqliteAccountRepository(plain).AddAsync(NamedAccount(), Ct);
        Assert.False(plain.IsEncrypted);
        Assert.Equal(DatabaseFileState.Plain, SqliteDatabase.Inspect(DbPath));

        await new SqliteAccountRepository(Open(Key)).ListAsync(Ct); // encrypted now
        SqliteConnection.ClearAllPools();

        await Assert.ThrowsAsync<LocalDatabaseLockedException>(() => Open(key: null).OpenAsync(Ct));
        Assert.Equal(DatabaseFileState.Encrypted, SqliteDatabase.Inspect(DbPath)); // untouched
    }

    [Fact]
    public async Task A_database_locked_while_the_key_is_unavailable_opens_once_the_key_can_be_read()
    {
        await new SqliteAccountRepository(Open(Key)).ListAsync(Ct); // encrypted
        SqliteConnection.ClearAllPools();

        string? available = null;
        var database = new SqliteDatabase(DbPath, NullLogger<SqliteDatabase>.Instance, _ => Task.FromResult(available));
        await Assert.ThrowsAsync<LocalDatabaseLockedException>(() => database.OpenAsync(Ct));

        available = Key;
        await using var connection = await database.OpenAsync(Ct);
        Assert.True(database.IsEncrypted);
        Assert.Equal(DatabaseFileState.Encrypted, SqliteDatabase.Inspect(DbPath));
    }

    [Fact]
    public async Task A_malformed_key_is_refused_before_touching_the_file()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Open("not-a-key'; DROP TABLE accounts; --").OpenAsync(Ct));
        Assert.Equal(DatabaseFileState.Missing, SqliteDatabase.Inspect(DbPath));
    }

    [Fact]
    public async Task A_key_shorter_than_64_hexadecimal_characters_is_refused()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Open(Key[..32]).OpenAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Open(Key + "00").OpenAsync(Ct));
        Assert.Equal(DatabaseFileState.Missing, SqliteDatabase.Inspect(DbPath));
    }

    [Fact]
    public async Task A_transient_failure_is_attempted_again_at_the_next_open()
    {
        var calls = 0;
        var database = new SqliteDatabase(DbPath, NullLogger<SqliteDatabase>.Instance, _ =>
            ++calls == 1 ? throw new IOException("credential store busy") : Task.FromResult<string?>(Key));

        await Assert.ThrowsAsync<IOException>(() => database.OpenAsync(Ct));
        await using var connection = await database.OpenAsync(Ct);

        Assert.Equal(2, calls);
        Assert.True(database.IsEncrypted);
    }

    [Fact]
    public async Task A_database_from_a_newer_version_keeps_failing_without_being_touched()
    {
        var plain = Open(key: null, withSource: false);
        await using (var connection = await plain.OpenAsync(Ct))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 9999;";
            await command.ExecuteNonQueryAsync(Ct);
        }

        SqliteConnection.ClearAllPools();
        var newer = Open(key: null, withSource: false);
        await Assert.ThrowsAsync<LocalDatabaseTooNewException>(() => newer.OpenAsync(Ct));
        await Assert.ThrowsAsync<LocalDatabaseTooNewException>(() => newer.OpenAsync(Ct));
    }

    [Fact]
    public async Task The_database_and_its_journal_files_are_readable_by_the_owner_only()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes only");
        var database = Open(Key);
        await new SqliteAccountRepository(database).AddAsync(NamedAccount(), Ct);

        foreach (var file in Directory.GetFiles(_directory, "shirmail.db*"))
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            }
        }
    }

    /// <summary>
    /// Opt-in check on a copy of a real profile database (never the original): set SHIRMAIL_DB_COPY to
    /// the path of the copy. Counts and full-text search must be the same once encrypted in place.
    /// </summary>
    [Fact]
    public async Task A_copy_of_a_real_database_is_encrypted_without_losing_anything()
    {
        var copy = Environment.GetEnvironmentVariable("SHIRMAIL_DB_COPY");
        Assert.SkipWhen(string.IsNullOrEmpty(copy), "SHIRMAIL_DB_COPY not set");
        Assert.Equal(DatabaseFileState.Plain, SqliteDatabase.Inspect(copy!));

        static async Task<(long Messages, long Accounts, long Hits)> Counts(SqliteDatabase database)
        {
            await using var connection = await database.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT (SELECT count(*) FROM messages), (SELECT count(*) FROM accounts), (SELECT count(*) FROM messages_fts WHERE messages_fts MATCH 'a*');";
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            await reader.ReadAsync(TestContext.Current.CancellationToken);
            return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
        }

        var before = await Counts(new SqliteDatabase(copy!, NullLogger<SqliteDatabase>.Instance));
        SqliteConnection.ClearAllPools();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var encrypted = new SqliteDatabase(copy!, NullLogger<SqliteDatabase>.Instance, _ => Task.FromResult<string?>(Key));
        var after = await Counts(encrypted);
        watch.Stop();
        TestContext.Current.TestOutputHelper?.WriteLine($"before {before}, after {after}, encrypted and opened in {watch.ElapsedMilliseconds} ms");

        Assert.True(encrypted.IsEncrypted);
        Assert.Equal(DatabaseFileState.Encrypted, SqliteDatabase.Inspect(copy!));
        Assert.Equal(before, after);
        Assert.True(before.Messages > 0);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

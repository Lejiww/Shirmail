// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Shirmail.Infrastructure.Storage;

/// <summary>What the start of a database file says about it.</summary>
public enum DatabaseFileState
{
    /// <summary>No file yet (or an empty one).</summary>
    Missing,

    /// <summary>A plain SQLite file: its header is readable.</summary>
    Plain,

    /// <summary>Encrypted by SQLite3 Multiple Ciphers: the header itself is encrypted.</summary>
    Encrypted,
}

/// <summary>The local database is encrypted and its key cannot be read from the credential store.</summary>
public sealed class LocalDatabaseLockedException : InvalidOperationException
{
    public LocalDatabaseLockedException()
        : base("The local database is encrypted and its key cannot be read from the credential store.")
    {
    }

    public LocalDatabaseLockedException(string message)
        : base(message)
    {
    }

    public LocalDatabaseLockedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The local database was created by a newer version of Shirmail and cannot be opened.</summary>
public sealed class LocalDatabaseTooNewException : InvalidOperationException
{
    public LocalDatabaseTooNewException()
        : base("The local database was created by a newer Shirmail.")
    {
    }

    public LocalDatabaseTooNewException(string message)
        : base(message)
    {
    }

    public LocalDatabaseTooNewException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Owns the SQLite file: creation with owner-only permissions, WAL mode, foreign keys and
/// versioned migrations (embedded <c>Migrations/NNNN_name.sql</c>, tracked by <c>user_version</c>).
/// With a key source, the file is encrypted by SQLite3 Multiple Ciphers: a new database
/// is created encrypted, an existing plain one is encrypted in place at the first start, and a
/// database that the stored key cannot read is set aside, never deleted.
/// </summary>
public sealed partial class SqliteDatabase
{
    private static readonly byte[] PlainHeader = "SQLite format 3\0"u8.ToArray();

    /// <summary>Length of the key: 32 bytes written in hexadecimal.</summary>
    private const int KeyLength = 64;

    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>The embedded migrations, read once per process.</summary>
    private static readonly Lazy<IReadOnlyList<(int Version, string Name, string Sql)>> EmbeddedMigrations = new(ReadMigrations);

    private readonly string _path;
    private readonly ILogger<SqliteDatabase> _logger;
    private readonly Func<CancellationToken, Task<string?>>? _key;
    private readonly Lock _gate = new();
    private Task? _initialization;
    private string _connectionString;

    /// <param name="key">
    /// Source of the encryption key, or null for a plain database (tests). When it gives no key
    /// (credential store unavailable), a plain database stays plain and an encrypted one cannot open.
    /// </param>
    public SqliteDatabase(string path, ILogger<SqliteDatabase> logger, Func<CancellationToken, Task<string?>>? key = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _logger = logger;
        _key = key;
        _connectionString = ConnectionString(null);
    }

    /// <summary>Whether the file is encrypted, once the database has been opened.</summary>
    public bool IsEncrypted { get; private set; }

    /// <summary>Reads the first bytes of a database file, without opening it.</summary>
    public static DatabaseFileState Inspect(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length == 0)
        {
            return DatabaseFileState.Missing;
        }

        Span<byte> header = stackalloc byte[16];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return read == header.Length && header.SequenceEqual(PlainHeader) ? DatabaseFileState.Plain : DatabaseFileState.Encrypted;
    }

    private string ConnectionString(string? key) => new SqliteConnectionStringBuilder
    {
        DataSource = _path,
        ForeignKeys = true,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = true,
        Password = key ?? string.Empty,
    }.ToString();

    public static int LatestVersion => EmbeddedMigrations.Value[^1].Version;

    /// <summary>
    /// Opens a connection after making sure the schema is up to date. A failed initialization is
    /// attempted again by the next call, unless it cannot change by itself (newer database). A locked
    /// database is attempted again too: the credential store that holds its key may answer only a little
    /// after the session opens (Shirmail launched with Windows).
    /// </summary>
    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        await Initialization().WaitAsync(cancellationToken);
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    public async Task<int> GetSchemaVersionAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        return await GetVersionAsync(connection);
    }

    private static async Task<int> GetVersionAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private Task Initialization()
    {
        lock (_gate)
        {
            if (_initialization is { IsFaulted: true } failed && !IsPermanent(failed.Exception?.InnerException))
            {
                _initialization = null;
            }

            return _initialization ??= Task.Run(InitializeAsync);
        }
    }

    private static bool IsPermanent(Exception? exception) =>
        exception is LocalDatabaseTooNewException;

    private static int GetVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<(int Version, string Name, string Sql)> ReadMigrations()
    {
        var assembly = typeof(SqliteDatabase).Assembly;
        return [.. assembly.GetManifestResourceNames()
            .Where(n => n.Contains(".Migrations.", StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .Select(n =>
            {
                var file = n[(n.IndexOf(".Migrations.", StringComparison.Ordinal) + ".Migrations.".Length)..];
                var version = int.Parse(file.AsSpan(0, file.IndexOf('_', StringComparison.Ordinal)), System.Globalization.CultureInfo.InvariantCulture);
                using var stream = assembly.GetManifestResourceStream(n)!;
                using var reader = new StreamReader(stream);
                return (version, file, reader.ReadToEnd());
            })
            .OrderBy(m => m.version)];
    }

    private async Task InitializeAsync()
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        if (_key is not null)
        {
            var key = await _key(CancellationToken.None).ConfigureAwait(false);
            if (key is not null && (key.Length != KeyLength || !key.All(char.IsAsciiHexDigit)))
            {
                throw new InvalidOperationException("The local database key has an unexpected format.");
            }

            UseKey(key);
        }

        Migrate();
    }

    /// <summary>Chooses how to open the file: encrypted with the key, or plain when there is none.</summary>
    private void UseKey(string? key)
    {
        var state = Inspect(_path);
        if (key is null)
        {
            if (state == DatabaseFileState.Encrypted)
            {
                throw new LocalDatabaseLockedException();
            }

            LogStaysPlain();
            return;
        }

        if (state == DatabaseFileState.Plain && !EncryptInPlace(key))
        {
            return; // Still plain and readable: nothing is lost, encryption is tried again at the next start.
        }

        if (Inspect(_path) == DatabaseFileState.Encrypted && !CanRead(key))
        {
            SetAside();
        }

        _connectionString = ConnectionString(key);
        IsEncrypted = true;
    }

    /// <summary>
    /// Encrypts an existing plain database (SQLite3 Multiple Ciphers <c>PRAGMA rekey</c>), then reads it
    /// back with the key. Rekeying needs a rollback journal, so WAL is folded in first and set again later.
    /// </summary>
    private bool EncryptInPlace(string key)
    {
        try
        {
            SqliteConnection.ClearAllPools();
            using (var connection = new SqliteConnection(ConnectionString(null)))
            {
                connection.Open();
                Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
                Execute(connection, "PRAGMA journal_mode=DELETE;");
                Execute(connection, $"PRAGMA rekey = '{key}';");
            }

            SqliteConnection.ClearAllPools();
            if (Inspect(_path) != DatabaseFileState.Encrypted || !CanRead(key))
            {
                LogEncryptionFailed("the file is not readable with the key after rekey");
                return false;
            }

            LogEncrypted();
            return true;
        }
        catch (SqliteException ex)
        {
            SqliteConnection.ClearAllPools();
            LogEncryptionFailed(ex.Message);
            return Inspect(_path) == DatabaseFileState.Encrypted && CanRead(key);
        }
    }

    private bool CanRead(string key)
    {
        try
        {
            using var connection = new SqliteConnection(ConnectionString(key));
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT count(*) FROM sqlite_master;";
            command.ExecuteScalar();
            return true;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 26)
        {
            // SQLITE_NOTADB: wrong key.
            return false;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>
    /// The stored key does not open this file (the credential store was reset, or the file comes from
    /// another profile). It is renamed, never deleted, and a new database is created in its place.
    /// </summary>
    private void SetAside()
    {
        var suffix = ".unreadable-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var extension in new[] { string.Empty, "-wal", "-shm" })
        {
            if (File.Exists(_path + extension))
            {
                File.Move(_path + extension, _path + suffix + extension);
            }
        }

        LogSetAside(Path.GetFileName(_path) + suffix);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Creates the file with owner-only permissions before SQLite does (Unix), so that it is never
    /// readable by others, and restricts an existing file and its WAL companions the same way.
    /// SQLite gives the <c>-wal</c> and <c>-shm</c> files it creates the permissions of the database.
    /// </summary>
    private void RestrictPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using var created = new FileStream(_path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = OwnerOnlyFile });
        }
        catch (IOException)
        {
            // Already there.
        }

        foreach (var extension in new[] { string.Empty, "-wal", "-shm" })
        {
            if (File.Exists(_path + extension))
            {
                File.SetUnixFileMode(_path + extension, OwnerOnlyFile);
            }
        }
    }

    private void Migrate()
    {
        RestrictPermissions();
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
        }

        var current = GetVersion(connection);
        var latest = LatestVersion;
        if (current > latest)
        {
            throw new LocalDatabaseTooNewException($"The local database (version {current}) was created by a newer Shirmail (supports {latest}).");
        }

        foreach (var (version, name, sql) in EmbeddedMigrations.Value.Where(m => m.Version > current))
        {
            using var transaction = connection.BeginTransaction();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = sql + $"\nPRAGMA user_version = {version};";
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            LogMigrated(name);
        }

        RestrictPermissions();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Local database migrated with {Migration}")]
    private partial void LogMigrated(string migration);

    [LoggerMessage(Level = LogLevel.Information, Message = "Local database encrypted in place")]
    private partial void LogEncrypted();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Local database could not be encrypted, it stays plain until the next start: {Reason}")]
    private partial void LogEncryptionFailed(string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No database key available: the local database stays unencrypted")]
    private partial void LogStaysPlain();

    [LoggerMessage(Level = LogLevel.Error, Message = "Local database unreadable with the stored key, set aside as {File}; a new one is created")]
    private partial void LogSetAside(string file);
}

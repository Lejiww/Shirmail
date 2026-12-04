// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Shirmail.Infrastructure.Platform.Logging;

/// <summary>
/// Minimal daily-rolling file logger. Messages pass through <see cref="LogRedactor"/> as a
/// safety net; log statements themselves must already avoid secrets and message content.
/// Lines are queued and written by one thread of their own to a file kept open, so that logging
/// never waits for the disk. Under Unix the folder is readable by its owner only, and so are the files.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private const int RetainedFiles = 7;

    /// <summary>Lines waiting at most; beyond (a disk that does not follow), new lines are dropped.</summary>
    private const int MaxQueuedLines = 10_000;

    private const UnixFileMode OwnerOnlyFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _directory;
    private readonly LogLevel _minimumLevel;
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new(StringComparer.Ordinal);
    private readonly BlockingCollection<(DateTime Day, string Line)> _queue = new(MaxQueuedLines);
    private readonly Thread _writer;
    private StreamWriter? _file;
    private DateTime _fileDay;
    private int _disposed;

    public FileLoggerProvider(string directory, LogLevel minimumLevel = LogLevel.Information)
    {
        _directory = directory;
        _minimumLevel = minimumLevel;
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, OwnerOnlyFolder);
        }

        PurgeOldFiles();
        _writer = new Thread(WriteLines) { IsBackground = true, Name = "Shirmail log writer" };
        _writer.Start();
    }

    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, name => new FileLogger(name, this));

    /// <summary>Writes the lines still waiting, then closes the file.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.CompleteAdding();
        _loggers.Clear();
        if (_writer.Join(TimeSpan.FromSeconds(5)))
        {
            _queue.Dispose(); // only once the writer no longer reads it
        }
    }

    internal bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= _minimumLevel;

    internal void Write(string category, LogLevel level, string message, Exception? exception)
    {
        var now = DateTimeOffset.Now;
        var line = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append(" [").Append(level.ToString().ToUpperInvariant()[..4]).Append("] ")
            .Append(category).Append(": ")
            .Append(LogRedactor.Redact(message));
        if (exception is not null)
        {
            // Type only: exception messages may echo server responses or user data.
            line.Append(" | ").Append(exception.GetType().FullName);
        }

        try
        {
            _queue.TryAdd((now.Date, line.ToString()));
        }
        catch (InvalidOperationException)
        {
            // Disposed (ObjectDisposedException included): logging must never crash the application.
        }
    }

    private void WriteLines()
    {
        foreach (var (day, line) in _queue.GetConsumingEnumerable())
        {
            try
            {
                FileFor(day)?.WriteLine(line);
                if (_queue.Count == 0)
                {
                    _file?.Flush();
                }
            }
            catch (IOException)
            {
                // Logging must never crash the application: the file is opened again for the next line.
                CloseFile();
            }
            catch (UnauthorizedAccessException)
            {
                CloseFile();
            }
        }

        CloseFile();
    }

    /// <summary>The open file of that day (a new file at midnight).</summary>
    private StreamWriter? FileFor(DateTime day)
    {
        if (_file is not null && day == _fileDay)
        {
            return _file;
        }

        CloseFile();
        var path = Path.Combine(_directory, $"shirmail-{day:yyyyMMdd}.log");
        var options = new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnlyFile;
        }

        var stream = new FileStream(path, options);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerOnlyFile);
        }

        _file = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        _fileDay = day;
        return _file;
    }

    private void CloseFile()
    {
        try
        {
            _file?.Dispose();
        }
        catch (IOException)
        {
        }

        _file = null;
    }

    private void PurgeOldFiles()
    {
        try
        {
            foreach (var old in new DirectoryInfo(_directory).GetFiles("shirmail-*.log")
                         .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                         .Skip(RetainedFiles))
            {
                old.Delete();
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class FileLogger(string category, FileLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                provider.Write(category, logLevel, formatter(state, exception), exception);
            }
        }
    }
}

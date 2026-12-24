// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;

namespace Shirmail.Android.Platform;

/// <summary>
/// Warnings and errors in the log of Android too: the files of the application are closed to everything else, and a
/// report made on a phone brings that log. The same lines as in the files, without any address, subject or name.
/// </summary>
internal sealed class LogcatLoggerProvider : ILoggerProvider
{
    private const string Tag = "Shirmail";

    public ILogger CreateLogger(string categoryName) => new Logcat(categoryName);

    public void Dispose()
    {
    }

    private sealed class Logcat(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel is LogLevel.Warning or LogLevel.Error or LogLevel.Critical;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var line = $"{category}: {formatter(state, exception)}{(exception is null ? string.Empty : $" ({exception.GetType().FullName})")}";
            global::Android.Util.Log.WriteLine(logLevel == LogLevel.Warning ? global::Android.Util.LogPriority.Warn : global::Android.Util.LogPriority.Error, Tag, line);
        }
    }
}

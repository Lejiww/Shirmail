// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Shirmail.Desktop.Services;

/// <summary>
/// Logs the steps of a launch with the time elapsed since the process started, so that a slow start can be
/// told apart (runtime, services, window, local data, network). Steps are fixed English names, no data.
/// </summary>
public static partial class StartupTimeline
{
    private static readonly DateTime ProcessStarted = ReadProcessStart();
    private static readonly HashSet<string> Logged = new(StringComparer.Ordinal);

    /// <summary>Where steps are logged; set once by the application. Without one, nothing is logged.</summary>
    public static ILogger? Logger { get; set; }

    /// <summary>Logs <paramref name="step"/> once per launch, with the milliseconds elapsed since the process started.</summary>
    public static void Mark(string step)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        if (Logger is not { } logger)
        {
            return;
        }

        lock (Logged)
        {
            if (!Logged.Add(step))
            {
                return;
            }
        }

        LogStep(logger, step, (long)(DateTime.UtcNow - ProcessStarted).TotalMilliseconds);
    }

    private static DateTime ReadProcessStart()
    {
        using var process = Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Startup: {Step} at {Elapsed} ms")]
    private static partial void LogStep(ILogger logger, string step, long elapsed);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Shirmail.Desktop.Services;

/// <summary>
/// Runs fire-and-forget UI work (event handlers, background refreshes) so that a failure is
/// observed and logged instead of crashing the dispatcher. The exception type and the methods it went through are
/// logged, never its message, which may hold an address or a subject.
/// </summary>
public static partial class UiTasks
{
    /// <summary>Where failures are logged; set once by the application. Without one, they go to the trace.</summary>
    public static ILogger? Logger { get; set; }

    /// <summary>Raised for every observed failure (tests and diagnostics).</summary>
    public static event EventHandler<Exception>? Failed;

    public static async void Observe(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            // Cancellation is a normal outcome of UI work (closing, switching account).
        }
#pragma warning disable CA1031 // Boundary of fire-and-forget UI work: never crash the dispatcher.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Report(ex);
        }
    }

    /// <summary>A failure the page dealt with (it says so, or does without what failed): logged as those of <see cref="Observe"/>.</summary>
    public static void Report(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (Logger is { } logger)
        {
            LogFailed(logger, TypeOf(error), PlaceOf(error));
        }
        else
        {
            Trace.TraceWarning("Background UI task failed: {0} ({1})", TypeOf(error), PlaceOf(error));
        }

        Failed?.Invoke(null, error);
    }

    /// <summary>An exception nothing caught, stopped at the edge of the interface.</summary>
    public static void ReportUnhandled(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (Logger is { } logger)
        {
            LogUnhandled(logger, TypeOf(error), PlaceOf(error));
        }
        else
        {
            Trace.TraceError("Unhandled UI exception: {0} ({1})", TypeOf(error), PlaceOf(error));
        }
    }

    private static string TypeOf(Exception error) => error.GetType().FullName ?? error.GetType().Name;

    /// <summary>The methods <paramref name="error"/> went through, the nearest first: names of the code, nothing of the user.</summary>
    internal static string PlaceOf(Exception error)
    {
        var methods = (error.StackTrace ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('(')[0])
            .Where(line => line.StartsWith("at ", StringComparison.Ordinal))
            .Select(line => line[3..])
            .Take(PlaceDepth);
        return string.Join(" < ", methods);
    }

    /// <summary>Enough to go from the framework, where most exceptions are thrown, back to the page that led there.</summary>
    private const int PlaceDepth = 24;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Background UI task failed: {ExceptionType} ({Place})")]
    private static partial void LogFailed(ILogger logger, string exceptionType, string place);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled UI exception: {ExceptionType} ({Place})")]
    private static partial void LogUnhandled(ILogger logger, string exceptionType, string place);
}

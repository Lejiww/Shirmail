// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Shirmail.Desktop.Services;

/// <summary>
/// Runs fire-and-forget UI work (event handlers, background refreshes) so that a failure is
/// observed and logged instead of crashing the dispatcher. The exception type only is logged (never its
/// message, which may hold an address or a subject).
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
            var type = ex.GetType().FullName ?? ex.GetType().Name;
            if (Logger is { } logger)
            {
                LogFailed(logger, type);
            }
            else
            {
                Trace.TraceWarning("Background UI task failed: {0}", type);
            }

            Failed?.Invoke(null, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Background UI task failed: {ExceptionType}")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}

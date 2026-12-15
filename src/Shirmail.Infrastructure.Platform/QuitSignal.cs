// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Preferences;

namespace Shirmail.Infrastructure.Platform;

/// <summary>
/// Windows: the installer asks every Shirmail of the user's session to end before it replaces the program, the
/// window (which a close only hides when it lives in the notification area) as well as the processes that relay
/// an assistant (<c>shirmail mcp</c>, which have no window to close). It sets a named event of the session, which
/// each of them waits on; a Shirmail started while the event is set ends at once. Elsewhere there is no signal.
/// </summary>
public sealed class QuitSignal : IAppActivation, IDisposable
{
    /// <summary>The event the installer sets (build/windows/shirmail.iss uses the same name).</summary>
    public const string EventName = @"Local\Shirmail.Quit";

    private readonly EventWaitHandle _event;
    private RegisteredWaitHandle? _wait;

    private QuitSignal(EventWaitHandle signal) => _event = signal;

    /// <summary>Waits for the installer's signal on Windows; null elsewhere, or when the event cannot be opened.</summary>
    public static QuitSignal? Create() => Create(EventName);

    /// <summary>The same on an event of another name (tests: never the one of the user's real Shirmail).</summary>
    internal static QuitSignal? Create(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return new QuitSignal(new EventWaitHandle(false, EventResetMode.ManualReset, name));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return null;
        }
    }

    /// <summary><paramref name="handler"/> runs once, on a background thread, when the installer asks Shirmail to end.</summary>
    public void OnRequested(Action handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _wait?.Unregister(null);
        _wait = ThreadPool.RegisterWaitForSingleObject(_event, (_, _) => handler(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _event.Dispose();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Shirmail.Application.Preferences;

namespace Shirmail.Infrastructure.Platform;

/// <summary>
/// One Shirmail per data directory: two processes would write the same database, drafts and preferences.
/// The first one holds a lock file in that directory and listens on a pipe of the current user; a later
/// launch finds the lock taken, asks the first one to show its window through the pipe, and ends.
/// The lock is released by the system when the process ends, however it ends.
/// </summary>
public sealed partial class SingleInstance : IAppActivation, IDisposable
{
    private const byte ShowWindow = 1;
    private const uint AnyProcess = 0xFFFFFFFF; // ASFW_ANY
    private const int Attempts = 2;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ListenRetry = TimeSpan.FromSeconds(1);

    private readonly FileStream _lock;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _listening;
    private readonly Lock _gate = new();
    private Action? _handler;
    private bool _pending;

    private SingleInstance(FileStream fileLock, string pipeName)
    {
        _lock = fileLock;
        _pipeName = pipeName;
        _listening = Task.Run(() => ListenAsync(_stop.Token));
    }

    /// <summary>
    /// Makes this process the one Shirmail of <paramref name="dataRoot"/>. Returns null when another one runs
    /// there; it was asked to show its window when <paramref name="activateRunning"/> is set.
    /// </summary>
    public static SingleInstance? Acquire(string dataRoot, bool activateRunning)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (TryAcquire(dataRoot) is { } instance)
            {
                return instance;
            }

            // No answer: the other one may be closing. Its lock is then about to be free.
            if (!activateRunning || TryActivateRunning(dataRoot, ConnectTimeout) || attempt == Attempts)
            {
                return null;
            }
        }
    }

    /// <summary>Takes the lock of <paramref name="dataRoot"/>, or returns null when a running Shirmail holds it.</summary>
    public static SingleInstance? TryAcquire(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        Directory.CreateDirectory(dataRoot);
        try
        {
            var fileLock = new FileStream(Path.Combine(dataRoot, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new SingleInstance(fileLock, PipeName(dataRoot));
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Asks the Shirmail running on <paramref name="dataRoot"/> to show its window. False when none answered in time.</summary>
    public static bool TryActivateRunning(string dataRoot, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName(dataRoot), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeout);

            // Windows lets only the process the user just started bring a window to the front: it hands that right over.
            if (OperatingSystem.IsWindows())
            {
                AllowSetForegroundWindow(AnyProcess);
            }

            client.WriteByte(ShowWindow);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void OnRequested(Action handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        bool pending;
        lock (_gate)
        {
            _handler = handler;
            pending = _pending;
            _pending = false;
        }

        if (pending)
        {
            handler();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _listening.Wait(ListenRetry);
        }
        catch (AggregateException)
        {
            // The listener ended with the cancellation.
        }

        _lock.Dispose();
        _stop.Dispose();
    }

    /// <summary>The pipe of a data directory: the same for every process of the user that names the same directory.</summary>
    internal static string PipeName(string dataRoot)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            path = path.ToUpperInvariant();
        }

        return "Shirmail-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)), 0, 16);
    }

    /// <summary>
    /// One caller at a time, one byte each: nothing a caller sends is interpreted beyond that byte. The pipe
    /// accepts the current user only.
    /// </summary>
    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[1];
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await using (server.ConfigureAwait(false))
                {
                    await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                    using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    reading.CancelAfter(ReadTimeout);
                    if (await server.ReadAsync(buffer, reading.Token).ConfigureAwait(false) == 1 && buffer[0] == ShowWindow)
                    {
                        Raise();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                // A caller that left early or sent nothing: the next one is served. A pipe that cannot be
                // opened is tried again later; Shirmail runs without it meanwhile.
                if (ex is not OperationCanceledException)
                {
                    try
                    {
                        await Task.Delay(ListenRetry, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }
    }

    private void Raise()
    {
        Action? handler;
        lock (_gate)
        {
            handler = _handler;
            _pending = handler is null;
        }

        handler?.Invoke();
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}

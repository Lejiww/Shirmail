// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Shirmail.Infrastructure.Platform.Assistants;

/// <summary>
/// The local pipe assistants reach Shirmail through: a named pipe on Windows, a Unix socket elsewhere, open to
/// the current user only, and listened to only while the user allows assistants. Each connection is served by
/// <c>serve</c> (the MCP server) until it closes. Nothing listens on the network.
/// </summary>
public sealed partial class AssistantPipeHost : IAsyncDisposable
{
    private static readonly TimeSpan ListenRetry = TimeSpan.FromSeconds(1);

    private readonly string _name;
    private readonly Func<Stream, CancellationToken, Task> _serve;
    private readonly ILogger<AssistantPipeHost> _logger;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _stop;
    private Task _listening = Task.CompletedTask;

    public AssistantPipeHost(string dataRoot, Func<Stream, CancellationToken, Task> serve, ILogger<AssistantPipeHost> logger)
    {
        _name = AssistantPipe.Name(dataRoot);
        _serve = serve;
        _logger = logger;
    }

    public bool IsListening
    {
        get
        {
            lock (_gate)
            {
                return _stop is not null;
            }
        }
    }

    /// <summary>Starts or stops listening; open connections end with it.</summary>
    public async Task SetListeningAsync(bool listening)
    {
        Task stopped;
        lock (_gate)
        {
            if (listening == (_stop is not null))
            {
                return;
            }

            if (listening)
            {
                _stop = new CancellationTokenSource();
                var token = _stop.Token;
                _listening = Task.Run(() => ListenAsync(token), CancellationToken.None);
                LogListening(true);
                return;
            }

            _stop!.Cancel();
            _stop.Dispose();
            _stop = null;
            stopped = _listening;
        }

        LogListening(false);
        try
        {
            await stopped.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        var sessions = new List<Task>();
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                var connected = server;
                server = null;
                sessions.RemoveAll(s => s.IsCompleted);
                sessions.Add(Task.Run(() => ServeAsync(connected, cancellationToken), CancellationToken.None));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                LogListenFailed(exception);
                try
                {
                    await Task.Delay(ListenRetry, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                if (server is not null)
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        await Task.WhenAll(sessions).ConfigureAwait(false);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                await _serve(pipe, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Listening stopped.
            }
            catch (IOException)
            {
                // The client went away.
            }
        }
    }

    public async ValueTask DisposeAsync() => await SetListeningAsync(false).ConfigureAwait(false);

    [LoggerMessage(Level = LogLevel.Information, Message = "Assistant pipe listening: {Listening}")]
    private partial void LogListening(bool listening);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Assistant pipe could not listen")]
    private partial void LogListenFailed(Exception exception);
}

/// <summary>
/// The <c>shirmail mcp</c> command an assistant starts: it relays its standard input and output to the pipe of
/// the running Shirmail, starting Shirmail in the background first when it is not running. When Shirmail does not
/// answer (assistants not allowed in its settings), every request gets an error saying so.
/// </summary>
public static class AssistantPipe
{
    public const string Command = "mcp";

    private static readonly TimeSpan FirstTry = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StartWait = TimeSpan.FromSeconds(30);

    /// <summary>Once the assistant has closed its side: how long Shirmail may stay silent before the relay ends, and the longest wait.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan LastAnswers = TimeSpan.FromSeconds(5);

    /// <summary>Said to the assistant when Shirmail cannot be reached.</summary>
    public const string Unreachable =
        "Shirmail does not accept assistants: open Shirmail, then Settings, Assistants, and turn on \"Let assistants use Shirmail\". Shirmail must keep running (it can stay in the notification area).";

    internal static string Name(string dataRoot) => SingleInstance.PipeName(dataRoot) + "-mcp";

    /// <summary>A connection to the pipe of the Shirmail of <paramref name="dataRoot"/>, or null when none answers in time.</summary>
    public static async Task<Stream?> ConnectAsync(string dataRoot, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var client = new NamedPipeClientStream(".", Name(dataRoot), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync((int)timeout.TotalMilliseconds, cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or UnauthorizedAccessException)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>
    /// Runs the command: relays <paramref name="input"/> and <paramref name="output"/> to Shirmail until either side
    /// closes. <paramref name="startShirmail"/> starts Shirmail in the background (false: it could not).
    /// </summary>
    public static async Task<int> RelayAsync(string dataRoot, Stream input, Stream output, Func<bool> startShirmail, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(startShirmail);
        var pipe = await ConnectAsync(dataRoot, FirstTry, cancellationToken).ConfigureAwait(false);
        if (pipe is null && SingleInstance.TryAcquire(dataRoot) is { } free)
        {
            // Not running: started in the background, then given time to open its pipe.
            free.Dispose();
            if (startShirmail())
            {
                var until = DateTime.UtcNow + StartWait;
                while (pipe is null && DateTime.UtcNow < until && !cancellationToken.IsCancellationRequested)
                {
                    pipe = await ConnectAsync(dataRoot, FirstTry, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (pipe is null)
        {
            await RefuseAsync(input, output, cancellationToken).ConfigureAwait(false);
            return 1;
        }

        await using (pipe.ConfigureAwait(false))
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var lastAnswer = Environment.TickCount64;
            var up = CopyAsync(input, pipe, null, stop.Token);
            var down = CopyAsync(pipe, output, () => Interlocked.Exchange(ref lastAnswer, Environment.TickCount64), stop.Token);
            await Task.WhenAny(up, down).ConfigureAwait(false);
            if (up.IsCompleted)
            {
                // The assistant is done: answers still on their way come back, then the relay stops once Shirmail is quiet.
                var until = Environment.TickCount64 + (long)LastAnswers.TotalMilliseconds;
                while (!down.IsCompleted && Environment.TickCount64 < until
                    && Environment.TickCount64 - Interlocked.Read(ref lastAnswer) < (long)Quiet.TotalMilliseconds * 2)
                {
                    await Task.WhenAny(down, Task.Delay(Quiet, cancellationToken)).ConfigureAwait(false);
                }
            }

            await stop.CancelAsync().ConfigureAwait(false);
        }

        return 0;
    }

    private static async Task CopyAsync(Stream from, Stream to, Action? copied, CancellationToken cancellationToken)
    {
        var buffer = new byte[1 << 16];
        try
        {
            int read;
            while ((read = await from.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                await to.FlushAsync(cancellationToken).ConfigureAwait(false);
                copied?.Invoke();
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // One side closed.
        }
    }

    /// <summary>Answers every request with an error that says what to do, until the assistant closes its side.</summary>
    internal static async Task RefuseAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false), leaveOpen: true);
        var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        await using var closing = writer.ConfigureAwait(false);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            JsonNode? id;
            try
            {
                var request = JsonNode.Parse(line) as JsonObject;
                if (request is null || !request.ContainsKey("id"))
                {
                    continue;
                }

                id = request["id"]?.DeepClone();
            }
            catch (JsonException)
            {
                continue;
            }

            var error = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = -32002, ["message"] = Unreachable } };
            await writer.WriteLineAsync(error.ToJsonString().AsMemory(), cancellationToken).ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

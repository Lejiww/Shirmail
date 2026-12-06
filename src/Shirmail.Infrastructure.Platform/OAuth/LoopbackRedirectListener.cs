// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Net.Sockets;
using System.Text;
using Shirmail.Application.Accounts;

namespace Shirmail.Infrastructure.Platform.OAuth;

/// <summary>
/// Receives the OAuth redirect on a random loopback port (RFC 8252 §7.3). Plain sockets are used
/// rather than HttpListener, which needs a URL reservation on Windows. Only <c>GET /</c> carrying
/// the expected <c>state</c> is accepted; anything else is answered with an error and ignored,
/// so another local process cannot end the sign-in. Connections are handled side by side: one that
/// says nothing cannot hold back the browser's. Nothing received is logged.
/// </summary>
internal sealed class LoopbackRedirectListener : IDisposable
{
    private const int MaxRequestBytes = 16 * 1024;

    /// <summary>Connections handled at the same time; more are closed at once.</summary>
    private const int MaxConnections = 8;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly List<TcpListener> _listeners = [];

    private LoopbackRedirectListener()
    {
    }

    public int Port { get; private set; }

    public static LoopbackRedirectListener Start()
    {
        var listener = new LoopbackRedirectListener();
        var v4 = new TcpListener(IPAddress.Loopback, 0);
        v4.Start();
        listener._listeners.Add(v4);
        listener.Port = ((IPEndPoint)v4.LocalEndpoint).Port;
        try
        {
            // "localhost" may resolve to ::1 first in the browser.
            var v6 = new TcpListener(IPAddress.IPv6Loopback, listener.Port);
            v6.Start();
            listener._listeners.Add(v6);
        }
        catch (SocketException)
        {
            // IPv6 disabled or port taken on ::1: IPv4 alone still works for 127.0.0.1.
        }

        return listener;
    }

    /// <summary>Waits for the redirect and returns its query parameters.</summary>
    /// <param name="returnAddress">
    /// Where the browser is sent after a valid redirect, instead of the closing page (an address that opens
    /// the application on a phone). Given by the application, never taken from the request.
    /// </param>
    public async Task<IReadOnlyDictionary<string, string>> WaitForRedirectAsync(string expectedState, OAuthBrowserPage page, CancellationToken cancellationToken, string? returnAddress = null)
    {
        if (returnAddress is not null && returnAddress.Any(char.IsControl))
        {
            throw new ArgumentException("The return address must be a single line.", nameof(returnAddress));
        }

        var accepts = _listeners.Select(l => l.AcceptTcpClientAsync(cancellationToken).AsTask()).ToList();
        var handlers = new List<Task<IReadOnlyDictionary<string, string>?>>();
        try
        {
            while (true)
            {
                var finished = await Task.WhenAny(accepts.Cast<Task>().Concat(handlers)).ConfigureAwait(false);
                if (finished is Task<IReadOnlyDictionary<string, string>?> handler && handlers.Remove(handler))
                {
                    if (await handler.ConfigureAwait(false) is { } parameters)
                    {
                        return parameters;
                    }

                    continue;
                }

                var index = accepts.IndexOf((Task<TcpClient>)finished);
                var client = await accepts[index].ConfigureAwait(false);
                accepts[index] = _listeners[index].AcceptTcpClientAsync(cancellationToken).AsTask();
                if (handlers.Count >= MaxConnections)
                {
                    client.Dispose();
                    continue;
                }

                handlers.Add(HandleOwnedAsync(client, expectedState, page, returnAddress, cancellationToken));
            }
        }
        finally
        {
            // What is still running ends on its own (time limit, listeners stopped): its outcome is observed, never thrown.
            foreach (var task in accepts.Cast<Task>().Concat(handlers))
            {
                _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    /// <summary>Handles one connection and closes it; a broken connection is no redirect.</summary>
    private static async Task<IReadOnlyDictionary<string, string>?> HandleOwnedAsync(TcpClient client, string expectedState, OAuthBrowserPage page, string? returnAddress, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                return await HandleAsync(client, expectedState, page, returnAddress, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException && !cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }
    }

    public void Dispose()
    {
        foreach (var listener in _listeners)
        {
            listener.Stop();
            listener.Dispose();
        }
    }

    private static async Task<IReadOnlyDictionary<string, string>?> HandleAsync(TcpClient client, string expectedState, OAuthBrowserPage page, string? returnAddress, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        var stream = client.GetStream();
        string? target;
        try
        {
            target = await ReadRequestTargetAsync(stream, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        if (target is null || !target.StartsWith('/'))
        {
            await RespondAsync(stream, 400, null, cancellationToken).ConfigureAwait(false);
            return null;
        }

        var mark = target.IndexOf('?', StringComparison.Ordinal);
        var query = mark >= 0 ? target[(mark + 1)..] : string.Empty;
        var path = mark >= 0 ? target[..mark] : target;
        if (path != "/")
        {
            await RespondAsync(stream, 404, null, cancellationToken).ConfigureAwait(false);
            return null;
        }

        var parameters = ParseQuery(query);
        if (!parameters.TryGetValue("state", out var state) || !OAuthPkce.FixedTimeEquals(state, expectedState))
        {
            await RespondAsync(stream, 400, null, cancellationToken).ConfigureAwait(false);
            return null;
        }

        var success = parameters.ContainsKey("code") && !parameters.ContainsKey("error");
        await RespondAsync(stream, returnAddress is null ? 200 : 303, Html(page, success), cancellationToken, returnAddress).ConfigureAwait(false);
        return parameters;
    }

    /// <summary>Reads the request line and headers, and returns the request target of a GET.</summary>
    private static async Task<string?> ReadRequestTargetAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxRequestBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            length += read;
            if (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0)
            {
                break;
            }
        }

        var text = Encoding.ASCII.GetString(buffer, 0, length);
        var lineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
        var parts = (lineEnd >= 0 ? text[..lineEnd] : text).Split(' ');
        return parts is ["GET", var target, var version] && version.StartsWith("HTTP/1.", StringComparison.Ordinal) ? target : null;
    }

    internal static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var name = Decode(equals >= 0 ? pair[..equals] : pair);
            var value = equals >= 0 ? Decode(pair[(equals + 1)..]) : string.Empty;

            // A repeated parameter is suspicious: keep the first one only.
            result.TryAdd(name, value);
        }

        return result;

        static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));
    }

    private static string Html(OAuthBrowserPage page, bool success)
    {
        var title = WebUtility.HtmlEncode(page.Title);
        var message = WebUtility.HtmlEncode(success ? page.SuccessMessage : page.FailureMessage);
        return $"""
            <!doctype html>
            <html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{title}</title>
            <style>body{"{"}font-family:system-ui,sans-serif;margin:15vh auto;max-width:32rem;padding:0 1rem;text-align:center;color:#1f2937;background:#f8fafc{"}"}
            @media (prefers-color-scheme: dark){"{"}body{"{"}color:#e5e7eb;background:#111827{"}"}{"}"}</style></head>
            <body><h1>{title}</h1><p>{message}</p></body></html>
            """;
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string? html, CancellationToken cancellationToken, string? location = null)
    {
        var body = Encoding.UTF8.GetBytes(html ?? string.Empty);
        var reason = status switch { 200 => "OK", 303 => "See Other", 404 => "Not Found", _ => "Bad Request" };
        var headers =
            $"HTTP/1.1 {status} {reason}\r\n" +
            (location is null ? string.Empty : $"Location: {location}\r\n") +
            "Content-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\n" +
            "Referrer-Policy: no-referrer\r\n" +
            "Connection: close\r\n\r\n";
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The browser went away; the parameters were already received.
        }
    }
}

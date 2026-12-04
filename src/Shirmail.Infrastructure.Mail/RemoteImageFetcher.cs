// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace Shirmail.Infrastructure.Mail;

/// <summary>Downloads one remote image as a data URI, or returns null when it cannot or must not be loaded.</summary>
internal interface IRemoteImageFetcher
{
    Task<string?> FetchAsync(Uri address, CancellationToken cancellationToken);
}

/// <summary>
/// Remote images of messages, fetched only with the user's consent:
/// <list type="bullet">
/// <item>no cookies, no referrer, a generic user agent, at most 3 redirections;</item>
/// <item>only public internet addresses, no system proxy (<see cref="PublicInternet"/>): a message must
/// not be able to reach a router or a local service;</item>
/// <item>PNG, JPEG, GIF or WebP recognized from their content (never SVG), 5 MB at most, 15 s at most.</item>
/// </list>
/// </summary>
internal sealed partial class HttpRemoteImageFetcher : IRemoteImageFetcher, IDisposable
{
    public const int MaxImageBytes = 5 * 1024 * 1024;
    private const int MaxCachedBytes = 48 * 1024 * 1024;
    private static readonly TimeSpan ImageTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _client;
    private readonly ILogger _logger;
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _cacheOrder = new();
    private long _cachedBytes;

    public HttpRemoteImageFetcher(ILogger<HttpRemoteImageFetcher> logger)
        : this(CreateHandler(), logger)
    {
    }

    internal HttpRemoteImageFetcher(HttpMessageHandler handler, ILogger logger)
    {
        _logger = logger;
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        foreach (var type in new[] { "image/png", "image/jpeg", "image/gif", "image/webp" })
        {
            _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue(type));
        }
    }

    public void Dispose() => _client.Dispose();

    public async Task<string?> FetchAsync(Uri address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Scheme is not ("http" or "https"))
        {
            return null;
        }

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(address.AbsoluteUri, out var cached))
            {
                return cached;
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ImageTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LogHttpStatus(_logger, (int)response.StatusCode);
                return null;
            }

            if (response.Content.Headers.ContentLength > MaxImageBytes)
            {
                LogNotLoaded(_logger, "too large");
                return null;
            }

            var bytes = await ReadLimitedAsync(response.Content, timeout.Token).ConfigureAwait(false);
            if (bytes is null || ImageType(bytes) is not { } type)
            {
                LogNotLoaded(_logger, bytes is null ? "too large" : "not an image");
                return null;
            }

            var dataUri = $"data:{type};base64,{Convert.ToBase64String(bytes)}";
            Remember(address.AbsoluteUri, dataUri);
            return dataUri;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogNotLoaded(_logger, "timeout");
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException or InvalidOperationException)
        {
            var reason = ex switch
            {
                HttpRequestException => "connection refused or failed",
                SocketException => "network error",
                IOException => "transfer interrupted",
                _ => "invalid request",
            };
            LogNotLoaded(_logger, reason);
            return null;
        }
    }

    /// <summary>Media type recognized from the first bytes; anything else (SVG, HTML, scripts…) is refused.</summary>
    internal static string? ImageType(ReadOnlySpan<byte> data) => data switch
    {
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x47, 0x49, 0x46, 0x38, 0x37 or 0x39, 0x61, ..] => "image/gif",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => null,
    };

    /// <summary>True for an address on the public internet (<see cref="PublicInternet.IsPublic"/>).</summary>
    internal static bool IsPublic(IPAddress address) => PublicInternet.IsPublic(address);

    internal static SocketsHttpHandler CreateHandler() => PublicInternet.CreateHandler(allowAutoRedirect: true, maxRedirects: 3);

    private static async Task<byte[]?> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var streamScope = stream.ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxImageBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(chunk);
        }

        return buffer.ToArray();
    }

    private void Remember(string key, string dataUri)
    {
        lock (_cacheLock)
        {
            if (dataUri.Length > MaxCachedBytes / 4 || !_cache.TryAdd(key, dataUri))
            {
                return;
            }

            _cacheOrder.Enqueue(key);
            _cachedBytes += dataUri.Length;
            while (_cachedBytes > MaxCachedBytes && _cacheOrder.TryDequeue(out var oldest))
            {
                if (_cache.Remove(oldest, out var removed))
                {
                    _cachedBytes -= removed.Length;
                }
            }
        }
    }

    // The address may carry personal tokens: only the reason is logged.
    [LoggerMessage(Level = LogLevel.Information, Message = "Remote image not loaded ({Reason})")]
    private static partial void LogNotLoaded(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Remote image not loaded (HTTP {StatusCode})")]
    private static partial void LogHttpStatus(ILogger logger, int statusCode);
}

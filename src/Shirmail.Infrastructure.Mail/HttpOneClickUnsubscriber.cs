// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net;
using Shirmail.Application.Mail;

namespace Shirmail.Infrastructure.Mail;

/// <summary>
/// RFC 8058 one-click unsubscribe: <c>POST List-Unsubscribe=One-Click</c> to the list's HTTPS link. The link comes
/// from an untrusted message: only public internet addresses, without system proxy (<see cref="PublicInternet"/>),
/// no cookie, no credential, at most a few redirects followed here and only to HTTPS, a short timeout. Only the
/// status of the answer is read, never its body.
/// </summary>
public sealed class HttpOneClickUnsubscriber : IOneClickUnsubscriber, IDisposable
{
    private const int MaxRedirects = 3;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly HttpClient _http;

    public HttpOneClickUnsubscriber()
        : this(CreateHandler())
    {
    }

    public HttpOneClickUnsubscriber(HttpMessageHandler handler)
    {
        _http = new HttpClient(handler) { Timeout = Timeout };
    }

    /// <summary>The handler of the default client: public addresses only, redirects not followed by itself.</summary>
    internal static SocketsHttpHandler CreateHandler() => PublicInternet.CreateHandler(allowAutoRedirect: false);

    public async Task<bool> PostAsync(Uri url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        var target = url;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (target.Scheme != Uri.UriSchemeHttps)
            {
                return false;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, target)
            {
                Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("List-Unsubscribe", "One-Click")]),
            };
            try
            {
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
                {
                    target = next.IsAbsoluteUri ? next : new Uri(target, next);
                    continue;
                }

                return response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.Accepted;
            }
            catch (HttpRequestException)
            {
                return false;
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }

        return false;
    }

    public void Dispose() => _http.Dispose();
}

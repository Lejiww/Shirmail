// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Accounts;
using Shirmail.Domain.Accounts;

namespace Shirmail.Infrastructure.Mail;

/// <summary>
/// Pictures of the accounts on the network, with the precautions of remote images (no cookies,
/// no proxy, public addresses only, 3 redirections at most) and HTTPS only:
/// <list type="bullet">
/// <item>the icon of a domain comes from its own website: its home page names it (largest touch icon or
/// icon first), else <c>/favicon.ico</c>; nothing but the domain is contacted;</item>
/// <item>Google: the "picture" of its user information, on googleusercontent.com only;</item>
/// <item>Microsoft: the photo of Microsoft Graph;</item>
/// <item>Gravatar: only the SHA-256 fingerprint of the address is sent, and only when the user allowed it.</item>
/// </list>
/// </summary>
public sealed partial class HttpAccountPictureSource : IAccountPictureSource, IDisposable
{
    private const int MaxPageBytes = 512 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(12);

    private readonly HttpClient _client;
    private readonly ILogger<HttpAccountPictureSource> _logger;

    public HttpAccountPictureSource(ILogger<HttpAccountPictureSource> logger)
        : this(HttpRemoteImageFetcher.CreateHandler(), logger)
    {
    }

    internal HttpAccountPictureSource(HttpMessageHandler handler, ILogger<HttpAccountPictureSource> logger)
    {
        _logger = logger;
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; Shirmail)");
    }

    public void Dispose() => _client.Dispose();

    public async Task<byte[]?> FetchDomainIconAsync(string domain, CancellationToken cancellationToken)
    {
        if (!IsDomain(domain))
        {
            return null;
        }

        foreach (var host in new[] { domain, $"www.{domain}" })
        {
            var home = new Uri($"https://{host}/");
            var (page, finalUri) = await GetTextAsync(home, cancellationToken).ConfigureAwait(false);
            var candidates = page is null ? [] : IconLinks(page, finalUri ?? home);
            foreach (var candidate in candidates.Append(new Uri(finalUri ?? home, "/favicon.ico")).Distinct())
            {
                if (await GetImageAsync(candidate, null, cancellationToken).ConfigureAwait(false) is { } image)
                {
                    LogDomainIcon(domain);
                    return image;
                }
            }

            if (page is not null)
            {
                break;
            }
        }

        return null;
    }

    public async Task<byte[]?> FetchProviderPhotoAsync(OAuthProvider provider, string accessToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var bearer = new AuthenticationHeaderValue("Bearer", accessToken);
        switch (provider)
        {
            case OAuthProvider.Google:
            {
                var (info, _) = await GetTextAsync(new Uri("https://openidconnect.googleapis.com/v1/userinfo"), cancellationToken, bearer).ConfigureAwait(false);
                return GooglePicture(info) is { } picture ? await GetImageAsync(picture, null, cancellationToken).ConfigureAwait(false) : null;
            }

            case OAuthProvider.Microsoft:
                return await GetImageAsync(new Uri("https://graph.microsoft.com/v1.0/me/photos/240x240/$value"), bearer, cancellationToken).ConfigureAwait(false)
                    ?? await GetImageAsync(new Uri("https://graph.microsoft.com/v1.0/me/photo/$value"), bearer, cancellationToken).ConfigureAwait(false);
            default:
                return null;
        }
    }

    public Task<byte[]?> FetchGravatarAsync(string emailAddress, CancellationToken cancellationToken) =>
        GetImageAsync(GravatarUri(emailAddress), null, cancellationToken);

    /// <summary>Gravatar address of a picture: the SHA-256 of the trimmed, lower-case address; 404 when none.</summary>
    internal static Uri GravatarUri(string emailAddress)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes((emailAddress ?? string.Empty).Trim().ToLowerInvariant()));
        return new Uri($"https://gravatar.com/avatar/{Convert.ToHexStringLower(hash)}?s=256&d=404");
    }

    /// <summary>Icons named by a home page, best first: touch icons, then icons by decreasing size; SVG left out.</summary>
    internal static IReadOnlyList<Uri> IconLinks(string html, Uri page)
    {
        var found = new List<(Uri Uri, int Rank)>();
        foreach (Match link in LinkTag().Matches(html))
        {
            var tag = link.Value;
            var rel = Attribute(tag, "rel")?.ToLowerInvariant() ?? string.Empty;
            var href = Attribute(tag, "href");
            if (href is null || !rel.Contains("icon", StringComparison.Ordinal) || rel.Contains("mask", StringComparison.Ordinal)
                || href.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || (Attribute(tag, "type")?.Contains("svg", StringComparison.OrdinalIgnoreCase) ?? false)
                || !Uri.TryCreate(page, WebUtility.HtmlDecode(href), out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                continue;
            }

            var size = Attribute(tag, "sizes") is { } sizes && SizeValue().Match(sizes) is { Success: true } m
                ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
                : 0;
            var rank = (rel.Contains("apple-touch-icon", StringComparison.Ordinal) ? 10_000 : 0) + Math.Min(size, 1024);
            found.Add((uri, rank));
        }

        return [.. found.OrderByDescending(f => f.Rank).Select(f => f.Uri).Distinct().Take(4)];
    }

    internal static Uri? GooglePicture(string? userInfo)
    {
        if (string.IsNullOrEmpty(userInfo))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(userInfo);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("picture", out var picture)
                && picture.GetString() is { } text
                && Uri.TryCreate(text, UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps
                && uri.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase))
            {
                // "=s96-c" asks for 96 pixels: a larger one stays sharp at any zoom.
                var sized = SizeSuffix().Replace(uri.AbsoluteUri, "=s256-c");
                return new Uri(sized == uri.AbsoluteUri && !uri.AbsoluteUri.Contains('=', StringComparison.Ordinal) ? uri.AbsoluteUri + "=s256-c" : sized);
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static bool IsDomain(string? domain) =>
        !string.IsNullOrWhiteSpace(domain) && domain.Length <= 253 && domain.Contains('.', StringComparison.Ordinal)
        && Uri.CheckHostName(domain) == UriHostNameType.Dns;

    private static string? Attribute(string tag, string name)
    {
        var match = Regex.Match(tag, $"""\b{name}\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        return match.Success ? (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value).Trim() : null;
    }

    private async Task<(string? Text, Uri? FinalUri)> GetTextAsync(Uri address, CancellationToken cancellationToken, AuthenticationHeaderValue? authorization = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Authorization = authorization;
            request.Headers.Accept.ParseAdd(authorization is null ? "text/html" : "application/json");
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var final = response.RequestMessage?.RequestUri;
            if (!response.IsSuccessStatusCode || final?.Scheme != Uri.UriSchemeHttps)
            {
                return (null, null);
            }

            var bytes = await ReadLimitedAsync(response, MaxPageBytes, timeout.Token).ConfigureAwait(false);
            return (bytes is null ? null : Encoding.UTF8.GetString(bytes), final);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested)
        {
            var host = address.Host;
            var error = exception.GetType().Name;
            LogRequestFailed(host, error);
            return (null, null);
        }
    }

    private async Task<byte[]?> GetImageAsync(Uri address, AuthenticationHeaderValue? authorization, CancellationToken cancellationToken)
    {
        if (address.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Authorization = authorization;
            request.Headers.Accept.ParseAdd("image/png, image/jpeg, image/gif, image/webp, image/x-icon, image/vnd.microsoft.icon, image/*;q=0.8");
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            {
                return null;
            }

            var image = await ReadLimitedAsync(response, AccountPictures.MaxImageBytes, timeout.Token).ConfigureAwait(false);
            return AccountPictures.IsImage(image) ? image : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested)
        {
            var host = address.Host;
            var error = exception.GetType().Name;
            LogRequestFailed(host, error);
            return null;
        }
    }

    private static async Task<byte[]?> ReadLimitedAsync(HttpResponseMessage response, int limit, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > limit)
        {
            return null;
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > limit)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }

    [GeneratedRegex("<link\\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex LinkTag();

    [GeneratedRegex("(\\d{1,4})x\\d{1,4}", RegexOptions.CultureInvariant, 100)]
    private static partial Regex SizeValue();

    [GeneratedRegex("=s\\d+(-c)?$", RegexOptions.CultureInvariant, 100)]
    private static partial Regex SizeSuffix();

    [LoggerMessage(Level = LogLevel.Information, Message = "Icon of domain {Domain} found")]
    private partial void LogDomainIcon(string domain);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Account picture request to {Host} failed: {Error}")]
    private partial void LogRequestFailed(string host, string error);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Net.Http.Headers;
using System.Text.Json;
using Shirmail.Application.Updates;

namespace Shirmail.Infrastructure.Platform.Updates;

/// <summary>
/// The releases of Shirmail on GitHub: the latest one is read from the public API, without any account,
/// cookie or identifier, and its files are downloaded over HTTPS from the release itself. Files whose
/// address is not under the releases of the repository are ignored.
/// </summary>
public sealed class GitHubReleaseFeed : IReleaseFeed
{
    public const string Repository = "Lejiww/Shirmail";

    private const int MaxTextBytes = 64 * 1024;
    private static readonly Uri Latest = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private static readonly string FilesPrefix = $"https://github.com/{Repository}/releases/download/";
    private readonly HttpClient _http;

    public GitHubReleaseFeed(HttpClient http)
    {
        _http = http;
    }

    public async Task<AppRelease?> GetLatestAsync(CancellationToken cancellationToken)
    {
        using var request = Request(Latest);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var closing = body.ConfigureAwait(false);
        try
        {
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
            return Parse(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A release as the API describes it (null: no version in its tag, or a draft or a preview).</summary>
    public static AppRelease? Parse(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object
            || Flag(release, "draft") || Flag(release, "prerelease")
            || AppRelease.ParseVersion(Text(release, "tag_name")) is not { } version
            || !Uri.TryCreate(Text(release, "html_url"), UriKind.Absolute, out var page) || page.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        var files = new List<ReleaseFile>();
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = Text(asset, "name");
                var url = Text(asset, "browser_download_url");
                if (!string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                    && url is not null && url.StartsWith(FilesPrefix, StringComparison.Ordinal)
                    && Uri.TryCreate(url, UriKind.Absolute, out var address)
                    && asset.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes))
                {
                    files.Add(new ReleaseFile(name, address, bytes));
                }
            }
        }

        return new AppRelease(version, page, files);
    }

    public async Task<string> ReadTextAsync(ReleaseFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        using var buffer = new MemoryStream();
        await CopyAsync(file, buffer, MaxTextBytes, null, cancellationToken).ConfigureAwait(false);
        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public Task DownloadAsync(ReleaseFile file, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(destination);
        return CopyAsync(file, destination, file.Size, progress, cancellationToken);
    }

    /// <summary>Copies at most <paramref name="limit"/> bytes: a longer answer is not the file announced.</summary>
    private async Task CopyAsync(ReleaseFile file, Stream destination, long limit, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (!file.Url.AbsoluteUri.StartsWith(FilesPrefix, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Not a file of a release.");
        }

        using var request = Request(file.Url);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException("The download left HTTPS.");
        }

        var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var closing = body.ConfigureAwait(false);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > limit)
            {
                throw new InvalidDataException("The file is larger than announced.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            progress?.Report(total);
        }
    }

    private static HttpRequestMessage Request(Uri address)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        // The API refuses a request without a client name; the name says nothing about the user.
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Shirmail", null));
        return request;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

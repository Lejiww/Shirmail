// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shirmail.Application.Calendar;

namespace Shirmail.Infrastructure.Calendar;

/// <summary>Answers of a calendar server read as text, never beyond a size: an untrusted server cannot fill the memory.</summary>
internal static class BoundedContent
{
    /// <summary>Largest answer read (a multiget of 50 events, or a page of 200 Graph events, is far below).</summary>
    public const int MaxBytes = 16 * 1024 * 1024;

    /// <summary>
    /// The body as text, read by blocks, in the charset the answer declares (UTF-8 otherwise; a byte order mark wins).
    /// Larger than <paramref name="maxBytes"/>: <see cref="CalendarServerProblem.Protocol"/>.
    /// </summary>
    public static async Task<string> ReadTextAsync(HttpContent content, CancellationToken cancellationToken, int maxBytes = MaxBytes)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Headers.ContentLength > maxBytes)
        {
            throw new CalendarServerException(CalendarServerProblem.Protocol, "answer too large");
        }

        using var buffered = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffered.Length + read > maxBytes)
                {
                    throw new CalendarServerException(CalendarServerProblem.Protocol, "answer too large");
                }

                buffered.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        buffered.Position = 0;
        using var reader = new StreamReader(buffered, EncodingOf(content), detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The body as JSON; an answer that is not JSON is <see cref="CalendarServerProblem.Protocol"/>.</summary>
    public static async Task<JsonNode?> ReadJsonAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var text = await ReadTextAsync(content, cancellationToken).ConfigureAwait(false);
        try
        {
            return text.Length == 0 ? null : JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new CalendarServerException(CalendarServerProblem.Protocol, "not JSON", ex);
        }
    }

    private static Encoding EncodingOf(HttpContent content)
    {
        var charset = content.Headers.ContentType?.CharSet?.Trim('"', ' ');
        if (string.IsNullOrEmpty(charset))
        {
            return Encoding.UTF8;
        }

        try
        {
            return Encoding.GetEncoding(charset);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}

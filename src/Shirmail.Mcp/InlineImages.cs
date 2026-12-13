// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Shirmail.Mcp;

/// <summary>An image carried inside the body of a message (a data URI in its HTML), not as an attachment.</summary>
public sealed record InlineImage(string ContentType, string Base64)
{
    /// <summary>Size of the image itself, before base64.</summary>
    public long Size => Base64.Length / 4 * 3 - (Base64.EndsWith("==", StringComparison.Ordinal) ? 2 : Base64.EndsWith('=') ? 1 : 0);
}

/// <summary>
/// The images of a message body are kept out of its HTML: an assistant reads the HTML with a short reference in
/// place of each image (<c>shirmail-inline-image:N</c>) and asks for the images it wants, one by one.
/// </summary>
public static partial class InlineImages
{
    public const string ReferencePrefix = "shirmail-inline-image:";

    [GeneratedRegex(@"data:(image/[a-z0-9.+-]+);base64,([A-Za-z0-9+/=\s]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex DataUri();

    /// <summary>The HTML with a reference in place of each embedded image, and the images in their order.</summary>
    public static (string Html, IReadOnlyList<InlineImage> Images) Extract(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var images = new List<InlineImage>();
        var replaced = DataUri().Replace(html, match =>
        {
            var data = string.Concat(match.Groups[2].Value.Where(c => !char.IsWhiteSpace(c)));
            images.Add(new InlineImage(match.Groups[1].Value.ToLowerInvariant(), data));
            return ReferencePrefix + (images.Count - 1);
        });
        return (replaced, images);
    }
}

/// <summary>What a tool gives back besides its JSON: an image the assistant can look at (MCP image content).</summary>
public static class ToolImages
{
    /// <summary>The key of a tool result that carries an image; the server turns it into an image content block.</summary>
    public const string Key = "$image";

    public static JsonObject With(JsonObject result, string contentType, string base64)
    {
        result[Key] = new JsonObject { ["mimeType"] = contentType, ["data"] = base64 };
        return result;
    }

    /// <summary>The image types an assistant can be shown as an image.</summary>
    public static bool IsViewable(string contentType) =>
        contentType.ToLowerInvariant() is "image/png" or "image/jpeg" or "image/jpg" or "image/gif" or "image/webp";
}

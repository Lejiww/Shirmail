// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;

namespace Shirmail.Infrastructure.Mail;

/// <summary>Sanitized HTML of a message, self-contained, and how many remote images were removed.</summary>
internal sealed record SanitizedHtml(string Html, int BlockedRemoteImages);

/// <summary>
/// Turns the untrusted HTML of a message into markup that is safe to display:
/// <list type="bullet">
/// <item>no script, frame, object, form or event handler (allow-list of tags and attributes);</item>
/// <item>links limited to http, https and mailto (opened only after the user sees the real address);</item>
/// <item>nothing is ever fetched: remote images are removed and counted, CSS <c>url()</c> is dropped,
/// and inline images (<c>cid:</c>) are replaced by data URIs of the message's own parts.</item>
/// </list>
/// </summary>
internal static partial class HtmlMailSanitizer
{
    /// <summary>Larger HTML is cut before parsing (protects against oversized or crafted messages).</summary>
    public const int MaxHtmlChars = 2_000_000;

    private static readonly string[] ForbiddenTags =
    [
        "form", "input", "button", "select", "option", "optgroup", "textarea", "fieldset", "legend", "datalist", "output",
        "audio", "video", "source", "track", "picture", "map", "area", "base", "link", "meta",
    ];

    /// <summary>The configured sanitizer, built once per thread (its configuration never changes afterwards).</summary>
    private static readonly ThreadLocal<HtmlSanitizer> Sanitizers = new(CreateSanitizer);

    /// <summary>The message being sanitized on this thread, read by the sanitizer's event handlers.</summary>
    [ThreadStatic]
    private static Pass? t_pass;

    private sealed class Pass(IReadOnlyDictionary<string, string> inlineImages)
    {
        public IReadOnlyDictionary<string, string> InlineImages { get; } = inlineImages;

        public int Blocked { get; set; }
    }

    public static SanitizedHtml Sanitize(string html, IReadOnlyDictionary<string, string> inlineImages)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(inlineImages);
        if (html.Length > MaxHtmlChars)
        {
            html = html[..MaxHtmlChars];
        }

        var pass = new Pass(inlineImages);
        var previous = t_pass;
        t_pass = pass;
        try
        {
            var clean = Sanitizers.Value!.Sanitize(html);
            return new SanitizedHtml(clean, pass.Blocked);
        }
        finally
        {
            t_pass = previous;
        }
    }

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedSchemes.Clear();
        foreach (var scheme in new[] { "http", "https", "mailto", "cid" })
        {
            sanitizer.AllowedSchemes.Add(scheme);
        }

        foreach (var tag in ForbiddenTags)
        {
            sanitizer.AllowedTags.Remove(tag);
        }

        sanitizer.AllowedTags.Add("style");

        // Plain style rules only: newsletters hide their mobile layout with classes (.mobile { display: none })
        // and show it with @media, which the renderer does not support. Imports, fonts and media rules go.
        sanitizer.AllowedAtRules.Clear();
        sanitizer.AllowedAtRules.Add(AngleSharp.Css.Dom.CssRuleType.Style);
        sanitizer.AllowedAttributes.Add("class");
        sanitizer.AllowDataAttributes = false;
        sanitizer.AllowedCssProperties.Remove("position");
        sanitizer.AllowedCssProperties.Remove("z-index");
        sanitizer.AllowedAttributes.Remove("srcset");
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is not IElement element)
            {
                return;
            }

            if (element.LocalName == "img" && t_pass is { } pass)
            {
                pass.Blocked += RewriteImage(element, pass.InlineImages);
            }

            if (element.LocalName == "a" && element.HasAttribute("href"))
            {
                // Links never open a new browsing context from the message itself.
                element.RemoveAttribute("target");
            }

            // Legacy background images of tables and cells are remote images too.
            element.RemoveAttribute("background");

            if (element.GetAttribute("style") is { } style && style.Contains("url(", StringComparison.OrdinalIgnoreCase))
            {
                element.SetAttribute("style", RemoveUrlDeclarations(style));
            }

            if (element.LocalName == "style")
            {
                element.TextContent = CssUrl().Replace(element.TextContent, "none");
            }
        };

        sanitizer.PostProcessDom += (_, e) => FinishDocument(e.Document);
        return sanitizer;
    }

    /// <summary>
    /// Keeps inline images as data URIs. A remote image loses its source: its address is kept in an
    /// inert attribute, so that it can be loaded later with the user's consent, but never
    /// by the renderer. Returns 1 for a remote image.
    /// </summary>
    private static int RewriteImage(IElement image, IReadOnlyDictionary<string, string> inlineImages)
    {
        var source = image.GetAttribute("src")?.Trim() ?? string.Empty;
        image.RemoveAttribute("src");
        if (source.StartsWith("cid:", StringComparison.OrdinalIgnoreCase)
            && inlineImages.TryGetValue(NormalizeContentId(source[4..]), out var dataUri))
        {
            image.SetAttribute("src", dataUri);
            return 0;
        }

        if (source.Length <= MaxRemoteUrlLength && Uri.TryCreate(source, UriKind.Absolute, out var remote)
            && remote.Scheme is "http" or "https")
        {
            image.SetAttribute(RemoteImageAttribute, remote.AbsoluteUri);
            return 1;
        }

        image.SetAttribute(BlockedMarker, string.Empty);
        return 0;
    }

    /// <summary>
    /// Last pass on the sanitized document, for the renderer (HTML 4 / CSS 2):
    /// images without a source are replaced by their alternative text (instead of empty frames),
    /// and colours written as <c>rgba()</c> by the CSS serializer become <c>#RRGGBB</c>, which the
    /// renderer understands (it draws nothing for colours it cannot read).
    /// </summary>
    private static void FinishDocument(IParentNode document)
    {
        foreach (var image in document.QuerySelectorAll($"img[{BlockedMarker}]").ToList())
        {
            ReplaceByAlternativeText(image);
        }

        foreach (var element in document.QuerySelectorAll("[style]"))
        {
            element.SetAttribute("style", RemoveInvisibleBorders(ToHexColors(element.GetAttribute("style")!)));
        }

        foreach (var style in document.QuerySelectorAll("style"))
        {
            style.TextContent = RemoveInvisibleBorderRules(ToHexColors(style.TextContent));
        }

        foreach (var link in document.QuerySelectorAll("td a[style]").ToList())
        {
            RebuildButton(link);
        }
    }

    /// <summary>An image that is not shown leaves its alternative text instead of an empty frame.</summary>
    internal static void ReplaceByAlternativeText(IElement image)
    {
        var alt = image.GetAttribute("alt")?.Trim();
        if (string.IsNullOrEmpty(alt))
        {
            image.Remove();
        }
        else
        {
            image.Replace(image.Owner!.CreateTextNode(alt));
        }
    }

    /// <summary>
    /// Borders of width 0 or of a transparent colour are dropped: the renderer draws them as solid
    /// black lines.
    /// </summary>
    internal static string RemoveInvisibleBorders(string style) => string.Join(';', style.Split(';').Where(declaration =>
    {
        var parts = declaration.Split(':', 2);
        if (parts.Length != 2 || !parts[0].Trim().StartsWith("border", StringComparison.OrdinalIgnoreCase)
            || parts[0].Contains("radius", StringComparison.OrdinalIgnoreCase) || parts[0].Contains("collapse", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var value = parts[1].Trim();
        return !(value.Contains("transparent", StringComparison.OrdinalIgnoreCase)
                 || value == "0" || value.StartsWith("0 ", StringComparison.Ordinal) || value.StartsWith("0px", StringComparison.OrdinalIgnoreCase)
                 || value.Equals("none", StringComparison.OrdinalIgnoreCase));
    }));

    /// <summary><see cref="RemoveInvisibleBorders"/> for the declarations of a style sheet.</summary>
    internal static string RemoveInvisibleBorderRules(string css) => CssDeclaration().Replace(css, match =>
        RemoveInvisibleBorders(match.Groups["declaration"].Value).Length == 0 ? match.Groups["start"].Value : match.Value);

    /// <summary>
    /// A link styled as a button (block-level box with a background) inside a table cell, the usual
    /// layout of newsletters, is laid out too short by the renderer: its vertical padding is not
    /// counted, which clips the text. It is rebuilt as the classic "bulletproof" button: a centred
    /// one-cell table carrying the background and the padding, the link keeping only its text style.
    /// </summary>
    private static void RebuildButton(IElement link)
    {
        var style = ParseStyle(link.GetAttribute("style")!);
        if (!style.TryGetValue("display", out var display) || display is not ("inline-block" or "block")
            || !style.TryGetValue("background-color", out var background) || background == "transparent")
        {
            return;
        }

        // Horizontal padding may sit on the link or on inline blocks inside it (Google's buttons).
        var horizontal = Padding(style, "left") ?? "24px";
        foreach (var inner in link.QuerySelectorAll("[style]"))
        {
            var innerStyle = ParseStyle(inner.GetAttribute("style")!);
            if (Padding(innerStyle, "left") is { } innerPadding)
            {
                horizontal = innerPadding;
            }

            foreach (var key in new[] { "display", "padding", "padding-left", "padding-right" })
            {
                innerStyle.Remove(key);
            }

            inner.SetAttribute("style", WriteStyle(innerStyle));
        }

        var cellStyle = $"background-color: {background}; padding: {Padding(style, "top") ?? "12px"} {horizontal} {Padding(style, "bottom") ?? "12px"} {horizontal}; text-align: center";
        foreach (var key in new[] { "display", "background-color", "background", "padding", "padding-top", "padding-bottom", "padding-left", "padding-right", "border-radius", "width", "border" })
        {
            style.Remove(key);
        }

        link.SetAttribute("style", WriteStyle(style));
        var owner = link.Owner!;
        var table = owner.CreateElement("table");
        table.SetAttribute("align", "center");
        table.SetAttribute("border", "0");
        table.SetAttribute("cellpadding", "0");
        table.SetAttribute("cellspacing", "0");
        var row = owner.CreateElement("tr");
        var cell = owner.CreateElement("td");
        cell.SetAttribute("style", cellStyle);
        link.Replace(table);
        table.AppendChild(row);
        row.AppendChild(cell);
        cell.AppendChild(link);
    }

    private static string? Padding(Dictionary<string, string> style, string side)
    {
        if (style.TryGetValue("padding-" + side, out var value))
        {
            return value;
        }

        if (!style.TryGetValue("padding", out var shorthand))
        {
            return null;
        }

        var parts = shorthand.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return (parts.Length, side) switch
        {
            (1, _) => parts[0],
            (2 or 3, "top") => parts[0],
            (2, "bottom") => parts[0],
            (3, "bottom") => parts[2],
            (2 or 3, _) => parts[1],
            (4, "top") => parts[0],
            (4, "right") => parts[1],
            (4, "bottom") => parts[2],
            (4, _) => parts[3],
            _ => null,
        };
    }

    private static Dictionary<string, string> ParseStyle(string style)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var declaration in style.Split(';'))
        {
            var parts = declaration.Split(':', 2);
            if (parts.Length == 2 && parts[0].Trim().Length > 0)
            {
                result[parts[0].Trim()] = parts[1].Trim();
            }
        }

        return result;
    }

    private static string WriteStyle(Dictionary<string, string> style) => string.Join("; ", style.Select(p => $"{p.Key}: {p.Value}"));

    internal static string ToHexColors(string css) => RgbaColor().Replace(css, match =>
    {
        var alpha = 1d;
        if (match.Groups["a"].Success && !double.TryParse(match.Groups["a"].Value, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out alpha))
        {
            return match.Value; // not a number (1..2): left as written
        }

        if (alpha <= 0)
        {
            return "transparent";
        }

        static int Channel(string value) => Math.Clamp(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), 0, 255);
        return $"#{Channel(match.Groups["r"].Value):X2}{Channel(match.Groups["g"].Value):X2}{Channel(match.Groups["b"].Value):X2}";
    });

    private static string RemoveUrlDeclarations(string style) =>
        string.Join(';', style.Split(';').Where(d => !d.Contains("url(", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Content-ID of a MIME part as written in <c>cid:</c> links (no angle brackets, case-insensitive).</summary>
    internal static string NormalizeContentId(string contentId) =>
        Uri.UnescapeDataString(contentId.Trim().Trim('<', '>')).ToLowerInvariant();

    private const string BlockedMarker = "data-shirmail-blocked";

    /// <summary>Address of a remote image, kept without <c>src</c>: nothing reads it but <see cref="RemoteImageLoader"/>.</summary>
    internal const string RemoteImageAttribute = "data-shirmail-remote";

    private const int MaxRemoteUrlLength = 4096;

    [GeneratedRegex(@"rgba?\(\s*(?<r>\d{1,3})\s*,\s*(?<g>\d{1,3})\s*,\s*(?<b>\d{1,3})\s*(?:,\s*(?<a>[\d.]+)\s*)?\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RgbaColor();

    [GeneratedRegex(@"url\s*\([^)]*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CssUrl();

    [GeneratedRegex(@"(?<start>[{;])(?<declaration>\s*border[a-z-]*\s*:[^;}]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CssDeclaration();
}

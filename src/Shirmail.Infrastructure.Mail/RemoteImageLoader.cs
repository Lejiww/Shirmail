// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.Logging;
using Shirmail.Application.Mail;

namespace Shirmail.Infrastructure.Mail;

/// <summary>
/// Turns the stored HTML of a message into the HTML that is rendered. Content hidden
/// by the message (inline or through a class of its style sheet: the mobile layout of newsletters, the
/// preview text) is removed, because the renderer draws hidden tables anyway. Each remote image
/// (kept by the sanitizer as an inert address) is checked by <see cref="TrackingPixelDetector"/> before
/// any request, then either inlined as a data URI, when the policy allows it, or removed: a blocked
/// image leaves its alternative text, a blocked tracking pixel leaves nothing. The output never
/// contains a remote address, so the renderer has nothing it could fetch.
/// </summary>
public sealed partial class RemoteImageLoader : IRemoteImages, IDisposable
{
    /// <summary>More images than this in one message are not loaded (counted as failed).</summary>
    public const int MaxImagesPerMessage = 80;

    private const int MaxParallelDownloads = 4;

    private readonly IRemoteImageFetcher _fetcher;

    public RemoteImageLoader(ILoggerFactory loggers)
        : this(new HttpRemoteImageFetcher(loggers.CreateLogger<HttpRemoteImageFetcher>()))
    {
    }

    internal RemoteImageLoader(IRemoteImageFetcher fetcher) => _fetcher = fetcher;

    public void Dispose() => (_fetcher as IDisposable)?.Dispose();

    public Task<PreparedHtml> PrepareAsync(string html, string recipientAddress, RemoteImagePolicy policy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(policy);

        // Parsing a newsletter takes tens of milliseconds: never on the caller's (UI) thread.
        return Task.Run(() => PrepareCoreAsync(html, recipientAddress, policy, cancellationToken), cancellationToken);
    }

    private async Task<PreparedHtml> PrepareCoreAsync(string html, string recipientAddress, RemoteImagePolicy policy, CancellationToken cancellationToken)
    {
        if (!html.Contains(HtmlMailSanitizer.RemoteImageAttribute, StringComparison.Ordinal) && !MayHideContent(html))
        {
            return new PreparedHtml(html, 0, 0, 0, 0);
        }

        var document = new HtmlParser().ParseDocument("<!doctype html><html><body>" + html);
        MarkClassHiddenElements(document);
        int blockedImages = 0, trackers = 0, blockedTrackers = 0, failed = 0;
        var details = new List<DetectedTracker>();
        var downloads = new List<(IElement Image, Uri Address)>();
        var remote = new List<(IElement Image, Uri Address)>();
        foreach (var image in document.QuerySelectorAll($"[{HtmlMailSanitizer.RemoteImageAttribute}]").ToList())
        {
            var value = image.GetAttribute(HtmlMailSanitizer.RemoteImageAttribute);
            image.RemoveAttribute(HtmlMailSanitizer.RemoteImageAttribute);
            image.RemoveAttribute("src");
            if (image.LocalName != "img" || !Uri.TryCreate(value, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
            {
                HtmlMailSanitizer.ReplaceByAlternativeText(image);
                continue;
            }

            remote.Add((image, address));
        }

        var visible = TrackingPixelDetector.VisibleAddresses(remote);
        foreach (var (image, address) in remote)
        {
            var reasons = TrackingPixelDetector.Reasons(image, address, recipientAddress, visible);
            var isTracker = reasons != TrackerReasons.None;
            if (!isTracker && TrackingPixelDetector.IsHidden(image))
            {
                // Part of a hidden layout: never displayed, so never requested nor counted.
                image.Remove();
                continue;
            }

            // Past the limit of images per message, a tracker the policy allows is not requested either.
            var requested = isTracker ? policy.LoadTrackers && downloads.Count < MaxImagesPerMessage : policy.LoadImages;
            if (isTracker)
            {
                trackers++;
                details.Add(new DetectedTracker(address, reasons, TrackingPixelDetector.ServiceOf(address), TrackingPixelDetector.DeclaredSize(image), !requested));
                if (policy.TrackerMark is { } label)
                {
                    MarkTracker(document, image, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{label} {trackers}"));
                }
            }

            if (isTracker ? !policy.LoadTrackers : !policy.LoadImages)
            {
                if (isTracker)
                {
                    blockedTrackers++;
                    image.Remove();
                }
                else
                {
                    blockedImages++;
                    HtmlMailSanitizer.ReplaceByAlternativeText(image);
                }

                continue;
            }

            if (downloads.Count >= MaxImagesPerMessage)
            {
                failed++;
                HtmlMailSanitizer.ReplaceByAlternativeText(image);
                continue;
            }

            downloads.Add((image, address));
        }

        var results = new string?[downloads.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, downloads.Count),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelDownloads, CancellationToken = cancellationToken },
            async (index, ct) => results[index] = await _fetcher.FetchAsync(downloads[index].Address, ct).ConfigureAwait(false)).ConfigureAwait(false);

        for (var i = 0; i < downloads.Count; i++)
        {
            if (results[i] is { } dataUri)
            {
                downloads[i].Image.SetAttribute("src", dataUri);
            }
            else
            {
                failed++;
                HtmlMailSanitizer.ReplaceByAlternativeText(downloads[i].Image);
            }
        }

        RemoveHiddenContent(document);
        return new PreparedHtml(document.Body!.InnerHtml, blockedImages, trackers, blockedTrackers, failed) { TrackerDetails = details.Count == 0 ? Array.Empty<DetectedTracker>() : details };
    }

    /// <summary>
    /// A label shown where the tracking pixel stands. It goes before the outermost element that hides
    /// the pixel, so that it is displayed and survives the removal of hidden content. Mail is laid out
    /// for a light page: the colours are fixed.
    /// </summary>
    private static void MarkTracker(IDocument document, IElement image, string text)
    {
        var mark = document.CreateElement("span");
        mark.SetAttribute("style", TrackerMarkStyle);
        mark.TextContent = text;
        var anchor = TrackingPixelDetector.VisibleAnchor(image);
        anchor.Parent?.InsertBefore(mark, anchor);
    }

    private const string TrackerMarkStyle =
        "display: inline-block; margin: 2px; padding: 2px 8px; border: 2px solid #D93025; border-radius: 4px; "
        + "background-color: #FDECEA; color: #B3261E; font-family: Arial, sans-serif; font-size: 12px; font-weight: bold; "
        + "line-height: 16px; white-space: nowrap";

    private static bool MayHideContent(string html) =>
        html.Contains("none", StringComparison.OrdinalIgnoreCase) || html.Contains("hidden", StringComparison.OrdinalIgnoreCase)
        || html.Contains("opacity", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Elements hidden by a simple class rule of the message's style sheet (<c>.mobile { display: none }</c>)
    /// get the same inline style, so that one test finds every hidden element.
    /// </summary>
    private static void MarkClassHiddenElements(IDocument document)
    {
        var classes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var style in document.QuerySelectorAll("style"))
        {
            foreach (System.Text.RegularExpressions.Match rule in HiddenClassRule().Matches(style.TextContent))
            {
                foreach (var selector in rule.Groups["selectors"].Value.Split(','))
                {
                    if (SimpleClass().Match(selector.Trim()) is { Success: true } simple)
                    {
                        classes.Add(simple.Groups["name"].Value);
                    }
                }
            }
        }

        if (classes.Count == 0)
        {
            return;
        }

        // One pass over the elements that have a class.
        foreach (var element in document.QuerySelectorAll("[class]"))
        {
            if (element.ClassList.Any(classes.Contains))
            {
                element.SetAttribute("style", "display: none; " + element.GetAttribute("style"));
            }
        }
    }

    private static void RemoveHiddenContent(IDocument document)
    {
        foreach (var element in document.Body!.QuerySelectorAll("*").ToList())
        {
            if (element.LocalName != "style" && element.Parent is not null && TrackingPixelDetector.HidesItsContent(element))
            {
                element.Remove();
            }
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<selectors>[^{}@]+)\{(?<body>[^{}]*\bdisplay\s*:\s*none\b[^{}]*)\}", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex HiddenClassRule();

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:[a-z0-9]+)?\.(?<name>-?[_a-z][_a-z0-9-]*)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SimpleClass();
}

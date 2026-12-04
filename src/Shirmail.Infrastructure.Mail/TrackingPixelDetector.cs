// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AngleSharp.Dom;
using Shirmail.Application.Mail;

namespace Shirmail.Infrastructure.Mail;

/// <summary>Why a remote image is treated as a tracking pixel.</summary>
internal enum TrackerSignal
{
    /// <summary>Declared 2 pixels or less in width or height: it cannot show anything.</summary>
    Invisible,

    /// <summary>
    /// The image is hidden (display, visibility, opacity, zero size) and stands alone: no alternative
    /// text, nothing else in the hidden block, and no visible image with the same address.
    /// </summary>
    Hidden,

    /// <summary>The address belongs to a known tracking service or has the shape of an open-tracking endpoint.</summary>
    KnownTracker,

    /// <summary>The address carries the reader's e-mail address (plain, encoded or hashed): it identifies who opens.</summary>
    PersonalAddress,
}

/// <summary>
/// Detects tracking pixels <b>before</b> any request, from the markup and the address only. An image
/// declared without size, visible, from an unknown service and with an opaque token cannot be told
/// apart from a real image without loading it: that case is not detected.
/// </summary>
internal static class TrackingPixelDetector
{
    private const double MaxInvisiblePixels = 2;

    private const TrackerReasons ReaderAddressForms =
        TrackerReasons.ReaderAddress | TrackerReasons.EncodedReaderAddress | TrackerReasons.HashedReaderAddress;

    /// <summary>
    /// Services whose images exist only to report openings (any subdomain), with the name shown to the
    /// reader when the operator of the domain is established.
    /// </summary>
    private static readonly (string Host, string? Service)[] TrackingHosts =
    [
        ("mailtrack.io", "Mailtrack"), ("mltrk.io", null), ("mailstat.us", null), ("awstrack.me", "Amazon SES"),
        ("pstmrk.it", "Postmark"), ("emltrk.com", "Litmus"), ("bl-1.com", null), ("mailfoogae.appspot.com", "Streak"),
        ("t.yesware.com", "Yesware"), ("track.hubspot.com", "HubSpot"), ("r.superhuman.com", "Superhuman"),
        ("track.mixmax.com", "Mixmax"), ("google-analytics.com", "Google Analytics"), ("doubleclick.net", "Google DoubleClick"),
        ("googleadservices.com", "Google Ads"), ("bat.bing.com", "Microsoft Advertising"), ("px.ads.linkedin.com", "LinkedIn Ads"),
        ("pixel.wp.com", "WordPress.com"), ("tracking.cirrusinsight.com", "Cirrus Insight"), ("getnotify.com", "GetNotify"),
        ("readnotify.com", "ReadNotify"), ("didtheyreadit.com", "DidTheyReadIt"),
    ];

    /// <summary>Path fragments of open-tracking endpoints of mailing services.</summary>
    private static readonly string[] TrackingPaths =
    [
        "/track/open", "/open.php", "/wf/open", "/tr/op/", "/e/o/", "/e/eo", "/on.jsp", "/open.aspx",
        "/trk/open", "/mail/open", "/email/open",
    ];

    /// <summary>Path segments (extension ignored) that name a tracking image.</summary>
    private static readonly HashSet<string> TrackingSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "opens", "opened", "openrate", "pixel", "pixels", "beacon", "tracking", "tracker", "trk",
        "impression", "impressions",
    };

    /// <summary>The strongest reason, or null for an image that is not a tracking pixel.</summary>
    /// <param name="visibleAddresses">Addresses of the images of the message that are not hidden.</param>
    public static TrackerSignal? Detect(IElement image, Uri address, string recipientAddress, IReadOnlySet<string> visibleAddresses)
    {
        var reasons = Reasons(image, address, recipientAddress, visibleAddresses);
        if (reasons.HasFlag(TrackerReasons.Invisible))
        {
            return TrackerSignal.Invisible;
        }

        if ((reasons & (TrackerReasons.KnownService | TrackerReasons.TrackingAddress)) != 0)
        {
            return TrackerSignal.KnownTracker;
        }

        if ((reasons & ReaderAddressForms) != 0)
        {
            return TrackerSignal.PersonalAddress;
        }

        return reasons.HasFlag(TrackerReasons.Hidden) ? TrackerSignal.Hidden : null;
    }

    /// <summary>
    /// Every reason that makes the image a tracking pixel; <see cref="TrackerReasons.None"/> for an
    /// ordinary image. A hidden image counts on its own only when it stands alone; next to another
    /// reason, being hidden is reported as a fact.
    /// </summary>
    public static TrackerReasons Reasons(IElement image, Uri address, string recipientAddress, IReadOnlySet<string> visibleAddresses)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(visibleAddresses);
        var reasons = IsInvisible(image) ? TrackerReasons.Invisible : TrackerReasons.None;
        if (IsTrackingHost(address, out _))
        {
            reasons |= TrackerReasons.KnownService;
        }
        else if (HasTrackingShape(address))
        {
            reasons |= TrackerReasons.TrackingAddress;
        }

        reasons |= ReaderAddressIn(address.OriginalString, recipientAddress);
        if (HidingElement(image) is { } hiding && (reasons != TrackerReasons.None || StandsAlone(image, hiding, address, visibleAddresses)))
        {
            reasons |= TrackerReasons.Hidden;
        }

        return reasons;
    }

    /// <summary>Name of the tracking service that owns the address, when it is a listed one with an established operator.</summary>
    public static string? ServiceOf(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return IsTrackingHost(address, out var service) ? service : null;
    }

    /// <summary>The size the message declares for the image ("1 × 1"), when both sides are given in pixels.</summary>
    public static string? DeclaredSize(IElement image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var style = Declarations(image);
        var width = Pixels(image.GetAttribute("width")) ?? Pixels(style.GetValueOrDefault("width"));
        var height = Pixels(image.GetAttribute("height")) ?? Pixels(style.GetValueOrDefault("height"));
        return width is { } w && height is { } h
            ? string.Create(CultureInfo.InvariantCulture, $"{w:0.##} × {h:0.##}")
            : null;
    }

    /// <summary>
    /// A hidden image that is part of a hidden layout (the mobile or desktop version of a newsletter,
    /// shown elsewhere by CSS media queries) is not a tracker: it has a text, shares its block with other
    /// content, or repeats an image that is shown. It is simply never loaded.
    /// </summary>
    private static bool StandsAlone(IElement image, IElement hiding, Uri address, IReadOnlySet<string> visibleAddresses)
    {
        if (!string.IsNullOrWhiteSpace(image.GetAttribute("alt")) || visibleAddresses.Contains(address.AbsoluteUri))
        {
            return false;
        }

        return ReferenceEquals(hiding, image)
            || (string.IsNullOrWhiteSpace(hiding.TextContent) && hiding.QuerySelectorAll("img").Length == 1);
    }

    /// <summary>Addresses of the images that are displayed (not hidden), for <see cref="Detect"/>.</summary>
    public static IReadOnlySet<string> VisibleAddresses(IEnumerable<(IElement Image, Uri Address)> images) =>
        images.Where(i => HidingElement(i.Image) is null).Select(i => i.Address.AbsoluteUri).ToHashSet(StringComparer.Ordinal);

    internal static bool IsInvisible(IElement image)
    {
        var style = Declarations(image);
        return IsTiny(image.GetAttribute("width")) || IsTiny(image.GetAttribute("height"))
            || IsTiny(style.GetValueOrDefault("width")) || IsTiny(style.GetValueOrDefault("height"))
            || IsTiny(style.GetValueOrDefault("max-width")) || IsTiny(style.GetValueOrDefault("max-height"));
    }

    internal static bool IsHidden(IElement image) => HidingElement(image) is not null;

    /// <summary>
    /// Where something must be inserted to be displayed at the place of the image: the image itself, or
    /// the outermost container that hides it.
    /// </summary>
    public static IElement VisibleAnchor(IElement image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var anchor = image;
        for (var element = image; element is not null && element.LocalName != "body"; element = element.ParentElement)
        {
            if (HidesItsContent(element, isContainer: !ReferenceEquals(element, image)))
            {
                anchor = element;
            }
        }

        return anchor;
    }

    /// <summary>The image itself or the nearest container that hides it.</summary>
    private static IElement? HidingElement(IElement image)
    {
        for (var element = image; element is not null && element.LocalName != "body"; element = element.ParentElement)
        {
            if (HidesItsContent(element, isContainer: !ReferenceEquals(element, image)))
            {
                return element;
            }
        }

        return null;
    }

    /// <summary>
    /// The element is hidden by its own attributes or inline style: hidden attribute, display none,
    /// visibility hidden, near-zero opacity, or (for a container) a zero size with hidden overflow.
    /// </summary>
    internal static bool HidesItsContent(IElement element, bool isContainer = true)
    {
        if (element.HasAttribute("hidden"))
        {
            return true;
        }

        var style = Declarations(element);
        return style.GetValueOrDefault("display") is "none"
            || style.GetValueOrDefault("visibility") is "hidden" or "collapse"
            || (style.GetValueOrDefault("opacity") is { } opacity && Number(opacity) is < 0.1)
            || (isContainer
                && (IsZero(style.GetValueOrDefault("width")) || IsZero(style.GetValueOrDefault("height"))
                    || IsZero(style.GetValueOrDefault("max-width")) || IsZero(style.GetValueOrDefault("max-height")))
                && style.GetValueOrDefault("overflow") is "hidden");
    }

    internal static bool IsKnownTracker(Uri address) => IsTrackingHost(address, out _) || HasTrackingShape(address);

    /// <summary>The host is a listed tracking service, or the Meta pixel (facebook.com/tr).</summary>
    private static bool IsTrackingHost(Uri address, out string? service)
    {
        var host = address.IdnHost.TrimEnd('.');
        foreach (var (listed, name) in TrackingHosts)
        {
            if (IsHostOrSubdomain(host, listed))
            {
                service = name;
                return true;
            }
        }

        if (IsHostOrSubdomain(host, "facebook.com") && address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is ["tr", ..])
        {
            service = "Meta";
            return true;
        }

        service = null;
        return false;
    }

    private static bool IsHostOrSubdomain(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    /// <summary>The address has the shape of an open-tracking endpoint, whatever its host.</summary>
    private static bool HasTrackingShape(Uri address)
    {
        var host = address.IdnHost.TrimEnd('.');
        var path = address.AbsolutePath;
        var pathAndHost = "/" + host + path;
        if (TrackingPaths.Any(p => pathAndHost.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Mailjet (*.mjt.lu/oo/…) and Mailgun-style tokens (/o/<long token>) on dedicated sending domains.
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 2 && segments[0] is ("oo" or "o") && segments[1].Length >= 20)
        {
            return true;
        }

        return segments.Any(s => TrackingSegments.Contains(Path.GetFileNameWithoutExtension(s)));
    }

    /// <summary>The reader's address in the URL, as is, URL-encoded, in Base64 or as an MD5, SHA-1 or SHA-256 hash.</summary>
    internal static bool CarriesAddress(string url, string recipientAddress) => ReaderAddressIn(url, recipientAddress) != TrackerReasons.None;

    /// <summary>The forms under which the URL carries the reader's address.</summary>
    private static TrackerReasons ReaderAddressIn(string url, string recipientAddress)
    {
        var address = (recipientAddress ?? string.Empty).Trim().ToLowerInvariant();
        if (address.Length < 3 || !address.Contains('@', StringComparison.Ordinal))
        {
            return TrackerReasons.None;
        }

        var forms = TrackerReasons.None;
        var decoded = Uri.UnescapeDataString(url.Replace('+', ' '));
        if (decoded.Contains(address, StringComparison.OrdinalIgnoreCase) || url.Contains(Uri.EscapeDataString(address), StringComparison.OrdinalIgnoreCase))
        {
            forms |= TrackerReasons.ReaderAddress;
        }

        var bytes = Encoding.UTF8.GetBytes(address);
        var base64 = Convert.ToBase64String(bytes).TrimEnd('=');
        var base64Url = base64.Replace('+', '-').Replace('/', '_');
        // Raw URL too: a "+" of standard Base64 reads as a space once the query is decoded.
        if (url.Contains(base64, StringComparison.Ordinal) || decoded.Contains(base64, StringComparison.Ordinal)
            || url.Contains(base64Url, StringComparison.Ordinal))
        {
            forms |= TrackerReasons.EncodedReaderAddress;
        }

#pragma warning disable CA5350, CA5351 // Weak hashes are what trackers use to hide the address; nothing is protected here.
        string[] hashes = [Convert.ToHexString(MD5.HashData(bytes)), Convert.ToHexString(SHA1.HashData(bytes)), Convert.ToHexString(SHA256.HashData(bytes))];
#pragma warning restore CA5350, CA5351
        if (hashes.Any(h => url.Contains(h, StringComparison.OrdinalIgnoreCase)))
        {
            forms |= TrackerReasons.HashedReaderAddress;
        }

        return forms;
    }

    private static Dictionary<string, string> Declarations(IElement element)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var declaration in (element.GetAttribute("style") ?? string.Empty).Split(';'))
        {
            var parts = declaration.Split(':', 2);
            if (parts.Length == 2 && parts[0].Trim().Length > 0)
            {
                result[parts[0].Trim()] = parts[1].Replace("!important", string.Empty, StringComparison.OrdinalIgnoreCase).Trim().ToLowerInvariant();
            }
        }

        return result;
    }

    /// <summary>A length of at most 2 pixels (plain number or <c>px</c>); percentages and other units are ignored.</summary>
    private static bool IsTiny(string? value) => Pixels(value) is { } pixels && pixels <= MaxInvisiblePixels;

    private static bool IsZero(string? value) => Pixels(value) is 0;

    private static double? Pixels(string? value)
    {
        var text = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.EndsWith("px", StringComparison.Ordinal))
        {
            text = text[..^2].Trim();
        }
        else if (text != "0" && !text.All(c => char.IsAsciiDigit(c) || c == '.'))
        {
            return null;
        }

        return Number(text);
    }

    private static double? Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}

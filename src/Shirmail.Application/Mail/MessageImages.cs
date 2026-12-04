// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Preferences;

namespace Shirmail.Application.Mail;

/// <summary>What may be fetched from the network for one display of a message.</summary>
public sealed record RemoteImagePolicy(bool LoadImages, bool LoadTrackers)
{
    /// <summary>Nothing is fetched: the display used for the first render and for quoting.</summary>
    public static readonly RemoteImagePolicy None = new(false, false);

    public bool LoadsAnything => LoadImages || LoadTrackers;

    /// <summary>
    /// When set, a visible label made of this text and the rank of the tracking pixel ("Tracking pixel 1")
    /// is left where each one stands in the message, blocked or not. Null leaves no trace of them.
    /// </summary>
    public string? TrackerMark { get; init; }
}

/// <summary>
/// HTML ready to render: every remote image is either inlined (data URI) or gone. Counts describe
/// what was found: <see cref="BlockedImages"/> and <see cref="BlockedTrackers"/> were not fetched,
/// <see cref="FailedImages"/> were requested but could not be loaded.
/// </summary>
public sealed record PreparedHtml(string Html, int BlockedImages, int Trackers, int BlockedTrackers, int FailedImages)
{
    /// <summary>One entry per tracking pixel counted in <see cref="Trackers"/>, in the order of the message.</summary>
    public IReadOnlyList<DetectedTracker> TrackerDetails { get; init; } = [];
}

/// <summary>Why an image is treated as a tracking pixel. Several reasons can hold for the same image.</summary>
[Flags]
public enum TrackerReasons
{
    None = 0,

    /// <summary>Declared 2 pixels or less in width or height.</summary>
    Invisible = 1,

    /// <summary>Hidden by the message (display, visibility, opacity, zero-size container).</summary>
    Hidden = 2,

    /// <summary>The host belongs to a listed tracking service.</summary>
    KnownService = 4,

    /// <summary>The address has the shape of an open-tracking endpoint.</summary>
    TrackingAddress = 8,

    /// <summary>The address carries the reader's e-mail address, plain or URL-encoded.</summary>
    ReaderAddress = 16,

    /// <summary>The address carries the reader's e-mail address in Base64.</summary>
    EncodedReaderAddress = 32,

    /// <summary>The address carries a hash (MD5, SHA-1, SHA-256) of the reader's e-mail address.</summary>
    HashedReaderAddress = 64,
}

/// <summary>
/// What is known of a tracking pixel from the message alone, before any request. The address can carry
/// a personal token: it is shown to the reader, never logged and never turned into a link.
/// </summary>
/// <param name="Service">Name of the tracking service, when the host is a listed one.</param>
/// <param name="DeclaredSize">Size declared by the message ("1 × 1"), when both sides are given in pixels.</param>
/// <param name="Blocked">True when no request was sent for this display.</param>
public sealed record DetectedTracker(Uri Address, TrackerReasons Reasons, string? Service, string? DeclaredSize, bool Blocked);

/// <summary>
/// Resolves the remote images of a stored (sanitized) HTML body for display. Tracking
/// pixels are detected before any request. Network failures never fail the message: an image that
/// cannot be loaded falls back to its alternative text.
/// </summary>
public interface IRemoteImages
{
    /// <param name="html">Stored HTML, as produced by the sanitizer at reception.</param>
    /// <param name="recipientAddress">Address of the account (a URL carrying it identifies the reader).</param>
    Task<PreparedHtml> PrepareAsync(string html, string recipientAddress, RemoteImagePolicy policy, CancellationToken cancellationToken);
}

/// <summary>Remote images of messages, loaded according to the user's privacy settings.</summary>
public sealed class MessageImages
{
    private readonly IRemoteImages _images;

    public MessageImages(IRemoteImages images)
    {
        ArgumentNullException.ThrowIfNull(images);
        _images = images;
    }

    /// <summary>
    /// Policy for one message: remote images load when the settings say so or the user asked for this
    /// message; tracking pixels load only when the user asked for this message, or when blocking them
    /// is turned off and images load.
    /// </summary>
    public static RemoteImagePolicy PolicyFor(UserPreferences preferences, bool imagesRequested, bool trackersRequested)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var loadImages = preferences.LoadRemoteImages || imagesRequested;
        return new RemoteImagePolicy(loadImages, trackersRequested || (loadImages && !preferences.BlockTrackingPixels));
    }

    public Task<PreparedHtml> PrepareAsync(string html, string recipientAddress, RemoteImagePolicy policy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(policy);
        return _images.PrepareAsync(html, recipientAddress ?? string.Empty, policy, cancellationToken);
    }
}

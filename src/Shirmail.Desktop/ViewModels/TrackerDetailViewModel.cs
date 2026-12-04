// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// One tracking pixel of the message, as listed next to its notice: where it points, why it was
/// recognized and whether its server was contacted. The address is text only, never a link: following
/// it would send the request the reader chose to block.
/// </summary>
public sealed record TrackerDetailViewModel(int Rank, string Host, string? Service, string Status, IReadOnlyList<string> Reasons, string? Size, string Address)
{
    private static readonly (TrackerReasons Reason, string Key)[] ReasonKeys =
    [
        (TrackerReasons.Invisible, "reading.trackers.reason.invisible"),
        (TrackerReasons.Hidden, "reading.trackers.reason.hidden"),
        (TrackerReasons.KnownService, "reading.trackers.reason.knownService"),
        (TrackerReasons.TrackingAddress, "reading.trackers.reason.trackingAddress"),
        (TrackerReasons.ReaderAddress, "reading.trackers.reason.readerAddress"),
        (TrackerReasons.EncodedReaderAddress, "reading.trackers.reason.encodedReaderAddress"),
        (TrackerReasons.HashedReaderAddress, "reading.trackers.reason.hashedReaderAddress"),
    ];

    /// <summary>The rank is the one of the label shown in the message.</summary>
    public string Title => string.Create(CultureInfo.InvariantCulture, $"{Rank}. {Host}");

    public bool HasService => Service is not null;

    public bool HasSize => Size is not null;

    public static TrackerDetailViewModel From(DetectedTracker tracker, int rank, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(localizer);
        return new TrackerDetailViewModel(
            rank,
            tracker.Address.IdnHost,
            tracker.Service is { } service ? localizer.Format("reading.trackers.detail.service", ("service", service)) : null,
            localizer[tracker.Blocked ? "reading.trackers.detail.blocked" : "reading.trackers.detail.requested"],
            [.. ReasonKeys.Where(r => tracker.Reasons.HasFlag(r.Reason)).Select(r => localizer[r.Key])],
            tracker.DeclaredSize is { } size ? localizer.Format("reading.trackers.detail.size", ("size", size)) : null,
            tracker.Address.OriginalString);
    }
}

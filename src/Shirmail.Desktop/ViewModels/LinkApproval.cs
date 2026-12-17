// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Desktop.Localization;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// A link about to open from received content (a message, the notes of an event): only web and mail links are
/// accepted, and the real address is shown before anything opens.
/// </summary>
internal static class LinkApproval
{
    /// <summary>The address the user agreed to open, or null (refused, or a kind of link that never opens).</summary>
    public static async Task<Uri?> ApproveAsync(IShellFeedback feedback, Localizer localizer, string? address)
    {
        ArgumentNullException.ThrowIfNull(feedback);
        ArgumentNullException.ThrowIfNull(localizer);
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https" or "mailto"))
        {
            feedback.Notify(localizer["reading.link.unsupported"]);
            return null;
        }

        return await feedback.ConfirmAsync(
                localizer["reading.link.title"],
                localizer.Format("reading.link.message", ("address", uri.AbsoluteUri)),
                localizer["reading.link.open"],
                destructive: false)
            ? uri
            : null;
    }
}

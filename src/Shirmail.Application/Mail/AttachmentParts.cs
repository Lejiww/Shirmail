// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Mail;

namespace Shirmail.Application.Mail;

/// <summary>
/// A message downloaded in a single request lists its attachments without their IMAP part
/// specifiers: they are asked from the server only when an attachment is saved or forwarded, which
/// keeps opening a message to one round trip.
/// </summary>
internal static class AttachmentParts
{
    /// <summary>
    /// <paramref name="attachments"/> with a part specifier for each one the server still has, matched
    /// by position, then by name and type. One request at most, none when they are all known already.
    /// </summary>
    public static async Task<IReadOnlyList<AttachmentInfo>> ResolveAsync(IImapSession session, uint uid, IReadOnlyList<AttachmentInfo> attachments, CancellationToken cancellationToken)
    {
        if (attachments.All(a => a.PartSpecifier is not null))
        {
            return attachments;
        }

        var parts = await session.FetchAttachmentsAsync(uid, cancellationToken).ConfigureAwait(false);
        var resolved = new List<AttachmentInfo>(attachments.Count);
        for (var i = 0; i < attachments.Count; i++)
        {
            var attachment = attachments[i];
            if (attachment.PartSpecifier is not null)
            {
                resolved.Add(attachment);
                continue;
            }

            var part = i < parts.Count && parts[i].FileName == attachment.FileName
                ? parts[i]
                : parts.FirstOrDefault(p => p.FileName == attachment.FileName && p.ContentType == attachment.ContentType)
                  ?? parts.FirstOrDefault(p => p.FileName == attachment.FileName);
            resolved.Add(attachment with { PartSpecifier = part?.PartSpecifier });
        }

        return resolved;
    }
}

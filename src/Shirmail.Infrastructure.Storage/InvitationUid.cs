// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Infrastructure.Storage;

/// <summary>The UID of the event of an invitation (iCalendar text), kept in <c>message_contents.calendar_uid</c>.</summary>
internal static class InvitationUid
{
    /// <summary>
    /// The UID property of the first VEVENT, outside its nested components (an alarm may have its own UID).
    /// Folded lines (CRLF followed by a space or a tab) are joined first. Null when there is none.
    /// </summary>
    public static string? Of(string? calendar)
    {
        if (string.IsNullOrEmpty(calendar))
        {
            return null;
        }

        var unfolded = calendar.Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n ", string.Empty, StringComparison.Ordinal)
            .Replace("\n\t", string.Empty, StringComparison.Ordinal);
        var depth = 0; // 0: outside an event, 1: in its own properties, more: in a nested component.
        foreach (var line in unfolded.Split('\n'))
        {
            if (line.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
            {
                if (depth > 0 || line.AsSpan(6).Trim().Equals("VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    depth++;
                }
            }
            else if (line.StartsWith("END:", StringComparison.OrdinalIgnoreCase))
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 1 && line.StartsWith("UID", StringComparison.OrdinalIgnoreCase) && line.Length > 3 && line[3] is ':' or ';')
            {
                var colon = line.IndexOf(':', StringComparison.Ordinal);
                var value = colon < 0 ? string.Empty : line[(colon + 1)..].Trim();
                return value.Length == 0 ? null : value;
            }
        }

        return null;
    }
}

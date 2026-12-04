// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Ical.Net.DataTypes;

namespace Shirmail.Infrastructure.Calendar;

/// <summary>Instants of Shirmail as Ical.Net times and back: whole days as dates, other times in the event's zone.</summary>
internal static class IcalTime
{
    /// <summary>The IANA zone, or UTC when it is unknown on this computer.</summary>
    public static string Zone(string zone) =>
        string.Equals(zone, "UTC", StringComparison.OrdinalIgnoreCase) || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _) ? "UTC" : zone;

    /// <summary>An instant as a date (whole day), a UTC time, or a local time of <paramref name="zone"/> (from <see cref="Zone"/>).</summary>
    public static CalDateTime At(DateTimeOffset instant, bool allDay, string zone)
    {
        if (allDay)
        {
            return new CalDateTime(DateOnly.FromDateTime(instant.UtcDateTime));
        }

        if (zone == "UTC")
        {
            return new CalDateTime(instant.UtcDateTime, "UTC", true);
        }

        var local = TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime;
        return new CalDateTime(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone, true);
    }

    /// <summary>A time as an instant; a date is midnight UTC.</summary>
    public static DateTimeOffset Instant(CalDateTime value, bool allDay) =>
        allDay || !value.HasTime
            ? new DateTimeOffset(value.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            : new DateTimeOffset(DateTime.SpecifyKind(value.AsUtc, DateTimeKind.Utc));
}

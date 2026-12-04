// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Ical.Net;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;
using Shirmail.Application.Calendar;
using IcalEvent = Ical.Net.CalendarComponents.CalendarEvent;
using ShirmailEvent = Shirmail.Domain.Calendar.CalendarEvent;

namespace Shirmail.Infrastructure.Calendar;

/// <summary>
/// Dates of a series computed by Ical.Net (RFC 5545 rules, in the time zone of the event: a weekly
/// meeting at 9:00 stays at 9:00 across daylight saving changes).
/// </summary>
public sealed class IcalRecurrenceExpander : IRecurrenceExpander
{
    /// <summary>Most occurrences returned for one period (a rule every minute on a month view stays bounded).</summary>
    public const int MaxOccurrences = 2_000;

    private static readonly EvaluationOptions Options = new() { MaxUnmatchedIncrementsLimit = 10_000 };

    public IReadOnlyList<DateTimeOffset> Occurrences(ShirmailEvent series, DateTimeOffset rangeStart, DateTimeOffset rangeEnd)
    {
        ArgumentNullException.ThrowIfNull(series);
        if (series.RecurrenceRule is not { } rule || rangeEnd <= rangeStart)
        {
            return [];
        }

        var duration = series.Duration;
        var first = rangeStart - duration;
        var result = new List<DateTimeOffset>();
        try
        {
            // The rule is read inside the try: a rule that cannot be read is handled like one that cannot be computed.
            var zone = IcalTime.Zone(series.TimeZone);
            var ical = new IcalEvent { DtStart = IcalTime.At(series.Start, series.IsAllDay, zone), DtEnd = IcalTime.At(series.End, series.IsAllDay, zone) };
            ical.RecurrenceRule = new RecurrenceRule(rule);
            foreach (var removed in series.ExceptionDates)
            {
                ical.ExceptionDates.Add(IcalTime.At(removed, series.IsAllDay, zone));
            }

            foreach (var occurrence in ical.GetOccurrences(IcalTime.At(first < series.Start ? series.Start : first, series.IsAllDay, zone), Options).TakeWhileBefore(IcalTime.At(rangeEnd, series.IsAllDay, zone)))
            {
                var start = IcalTime.Instant(occurrence.Period.StartTime, series.IsAllDay);
                if (start < rangeEnd && start + duration > rangeStart)
                {
                    result.Add(start);
                    if (result.Count == MaxOccurrences)
                    {
                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or EvaluationException)
        {
            // A rule that cannot be computed shows its first date only, never breaks the calendar.
            return series.Start < rangeEnd && series.End > rangeStart ? [series.Start] : [];
        }

        return result;
    }

    public bool IsValid(string rule)
    {
        if (string.IsNullOrWhiteSpace(rule) || rule.Length > 1_000)
        {
            return false;
        }

        try
        {
            var pattern = new RecurrenceRule(rule.Trim());
            if (!Enum.IsDefined(pattern.Frequency) || pattern.Interval < 1)
            {
                return false;
            }

            var probe = new IcalEvent { DtStart = new CalDateTime(2026, 1, 5, 9, 0, 0, "UTC"), DtEnd = new CalDateTime(2026, 1, 5, 10, 0, 0, "UTC") };
            probe.RecurrenceRule = pattern;
            _ = probe.GetOccurrences(null, Options).Take(3).ToList();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or EvaluationException)
        {
            return false;
        }
    }
}

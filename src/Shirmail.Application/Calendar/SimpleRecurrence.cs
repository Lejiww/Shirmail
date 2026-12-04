// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;

namespace Shirmail.Application.Calendar;

/// <summary>The repetitions offered by the event editor; any other rule is kept as it is ("Custom").</summary>
public enum RepeatKind
{
    None,
    Daily,
    Weekdays,
    Weekly,
    Monthly,
    Yearly,
    Custom,
}

/// <summary>When a series stops.</summary>
public enum RepeatEnd
{
    Never,
    OnDate,
    AfterCount,
}

/// <summary>
/// A repetition as the editor shows it, read from and written to an iCalendar rule. Weekly repeats on the
/// weekday of the start, monthly on its day of the month, yearly on its date.
/// </summary>
public sealed record SimpleRecurrence(RepeatKind Kind, RepeatEnd End = RepeatEnd.Never, DateOnly? Until = null, int Count = 10)
{
    public const int MaxCount = 999;

    private static readonly string[] Weekdays = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

    /// <summary>Reads a rule; a rule the editor does not offer is <see cref="RepeatKind.Custom"/>.</summary>
    public static SimpleRecurrence Parse(string? rule, DateTimeOffset localStart)
    {
        if (string.IsNullOrWhiteSpace(rule))
        {
            return new SimpleRecurrence(RepeatKind.None);
        }

        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in rule.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equal = part.IndexOf('=', StringComparison.Ordinal);
            if (equal <= 0 || !parts.TryAdd(part[..equal], part[(equal + 1)..]))
            {
                return new SimpleRecurrence(RepeatKind.Custom);
            }
        }

        var end = RepeatEnd.Never;
        DateOnly? until = null;
        var count = 10;
        if (parts.Remove("UNTIL", out var untilText))
        {
            if (DateTime.TryParseExact(untilText, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var instant))
            {
                // A UTC limit is read on the local calendar of the event.
                (end, until) = (RepeatEnd.OnDate, DateOnly.FromDateTime(new DateTimeOffset(instant, TimeSpan.Zero).ToOffset(localStart.Offset).DateTime));
            }
            else if (DateOnly.TryParseExact(untilText[..Math.Min(8, untilText.Length)], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                (end, until) = (RepeatEnd.OnDate, date);
            }
            else
            {
                return new SimpleRecurrence(RepeatKind.Custom);
            }
        }

        if (parts.Remove("COUNT", out var countText))
        {
            if (end != RepeatEnd.Never || !int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1)
            {
                return new SimpleRecurrence(RepeatKind.Custom);
            }

            end = RepeatEnd.AfterCount;
        }

        if (parts.TryGetValue("INTERVAL", out var interval) && interval == "1")
        {
            parts.Remove("INTERVAL");
        }

        parts.Remove("WKST");
        parts.TryGetValue("FREQ", out var frequency);
        var kind = (frequency?.ToUpperInvariant(), parts.Count) switch
        {
            ("DAILY", 1) => RepeatKind.Daily,
            ("WEEKLY", 2) when Same(parts.GetValueOrDefault("BYDAY"), "MO,TU,WE,TH,FR") => RepeatKind.Weekdays,
            ("WEEKLY", 1) => RepeatKind.Weekly,
            ("WEEKLY", 2) when Same(parts.GetValueOrDefault("BYDAY"), Weekdays[(int)localStart.DayOfWeek]) => RepeatKind.Weekly,
            ("MONTHLY", 1) => RepeatKind.Monthly,
            ("MONTHLY", 2) when parts.GetValueOrDefault("BYMONTHDAY") == localStart.Day.ToString(CultureInfo.InvariantCulture) => RepeatKind.Monthly,
            ("YEARLY", 1) => RepeatKind.Yearly,
            _ => RepeatKind.Custom,
        };
        return kind == RepeatKind.Custom ? new SimpleRecurrence(RepeatKind.Custom) : new SimpleRecurrence(kind, end, until, count);
    }

    /// <summary>
    /// The rule for an event starting at <paramref name="localStart"/> (local time of the event), or null for no repetition.
    /// <paramref name="custom"/> is the rule kept when the kind is <see cref="RepeatKind.Custom"/>.
    /// </summary>
    public string? ToRule(DateTimeOffset localStart, bool allDay, string? custom = null)
    {
        var rule = Kind switch
        {
            RepeatKind.None => null,
            RepeatKind.Daily => "FREQ=DAILY",
            RepeatKind.Weekdays => "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR",
            RepeatKind.Weekly => $"FREQ=WEEKLY;BYDAY={Weekdays[(int)localStart.DayOfWeek]}",
            RepeatKind.Monthly => $"FREQ=MONTHLY;BYMONTHDAY={localStart.Day.ToString(CultureInfo.InvariantCulture)}",
            RepeatKind.Yearly => "FREQ=YEARLY",
            _ => string.IsNullOrWhiteSpace(custom) ? null : custom,
        };
        if (rule is null || Kind == RepeatKind.Custom)
        {
            return rule;
        }

        return End switch
        {
            // The last day is included: until the end of that day, in UTC as RFC 5545 asks for timed events.
            RepeatEnd.OnDate when Until is { } until => allDay
                ? $"{rule};UNTIL={until.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}"
                : $"{rule};UNTIL={new DateTimeOffset(until.ToDateTime(new TimeOnly(23, 59, 59)), localStart.Offset).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}",
            RepeatEnd.AfterCount => $"{rule};COUNT={Math.Clamp(Count, 1, MaxCount).ToString(CultureInfo.InvariantCulture)}",
            _ => rule,
        };
    }

    private static bool Same(string? days, string expected) =>
        days is not null && days.Split(',').Order(StringComparer.Ordinal).SequenceEqual(expected.Split(',').Order(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);
}

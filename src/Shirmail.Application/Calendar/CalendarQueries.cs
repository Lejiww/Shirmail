// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Calendar;

namespace Shirmail.Application.Calendar;

/// <summary>What the calendar shows: calendars, and the occurrences of their events in a period.</summary>
public sealed class CalendarQueries
{
    private readonly ICalendarStore _store;
    private readonly IRecurrenceExpander _recurrence;

    public CalendarQueries(ICalendarStore store, IRecurrenceExpander recurrence)
    {
        _store = store;
        _recurrence = recurrence;
    }

    public Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken) => _store.ListCalendarsAsync(cancellationToken);

    /// <summary>
    /// Occurrences of the events of the visible calendars that overlap [<paramref name="rangeStart"/>, <paramref name="rangeEnd"/>), by start.
    /// A changed occurrence replaces the date it had in its series; a cancelled one is not shown.
    /// </summary>
    public async Task<IReadOnlyList<EventOccurrence>> OccurrencesAsync(DateTimeOffset rangeStart, DateTimeOffset rangeEnd, CancellationToken cancellationToken)
    {
        if (rangeEnd <= rangeStart)
        {
            return [];
        }

        var calendars = (await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false)).Where(c => c.IsVisible).Select(c => c.Id).ToList();
        if (calendars.Count == 0)
        {
            return [];
        }

        var events = await _store.ListEventsAsync(calendars, rangeStart, rangeEnd, cancellationToken).ConfigureAwait(false);
        return Expand(events, rangeStart, rangeEnd, _recurrence);
    }

    /// <summary>Most events a calendar search returns.</summary>
    public const int MaxSearchResults = 100;

    /// <summary>How far back a calendar search looks.</summary>
    public static readonly TimeSpan SearchPast = TimeSpan.FromDays(3 * 366);

    /// <summary>How far ahead a calendar search looks.</summary>
    public static readonly TimeSpan SearchAhead = TimeSpan.FromDays(3 * 366);

    /// <summary>
    /// The events of the visible calendars whose title, place, notes or participants contain every word of
    /// <paramref name="text"/> (capitals and accents ignored), one line per event: a series shows its next date (or
    /// its last one), a date changed in a series shows on its own. Coming events first, the soonest first, then past
    /// events, the latest first; at most <see cref="MaxSearchResults"/>.
    /// </summary>
    public async Task<IReadOnlyList<EventOccurrence>> SearchAsync(string text, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var words = (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return [];
        }

        var calendars = (await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false)).Where(c => c.IsVisible).Select(c => c.Id).ToList();
        if (calendars.Count == 0)
        {
            return [];
        }

        var from = now - SearchPast;
        var to = now + SearchAhead;
        var events = await _store.ListEventsAsync(calendars, from, to, cancellationToken).ConfigureAwait(false);
        var found = events.Where(e => words.All(w => Matches(e, w))).ToHashSet(ReferenceEqualityComparer.Instance);
        if (found.Count == 0)
        {
            return [];
        }

        // A series is expanded with its changed dates (they take the place of their date); only what matched is kept,
        // one line per series (its next date, else its last) and one per changed date.
        var families = found.Cast<CalendarEvent>().Select(e => (e.CalendarId, e.Uid)).ToHashSet();
        var lines = Expand([.. events.Where(e => families.Contains((e.CalendarId, e.Uid)))], from, to, _recurrence)
            .Where(o => found.Contains(o.Event))
            .GroupBy(o => (o.Event.CalendarId, o.Event.Uid, o.Event.RecurrenceId))
            .Select(g => g.FirstOrDefault(o => o.End > now) ?? g.Last())
            .ToList();
        var coming = lines.Where(o => o.End > now).OrderBy(o => o.Start);
        var past = lines.Where(o => o.End <= now).OrderByDescending(o => o.Start);
        return [.. coming.Concat(past).Take(MaxSearchResults)];
    }

    private static readonly System.Globalization.CompareInfo Compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;

    private const System.Globalization.CompareOptions Loose = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;

    private static bool Matches(CalendarEvent item, string word) =>
        Contains(item.Title, word) || Contains(item.Location, word) || Contains(item.Description, word)
        || (item.Organizer is { } organizer && (Contains(organizer.Name, word) || Contains(organizer.Email, word)))
        || item.Attendees.Any(a => Contains(a.Name, word) || Contains(a.Email, word));

    private static bool Contains(string? text, string word) => !string.IsNullOrEmpty(text) && Compare.IndexOf(text, word, Loose) >= 0;

    /// <summary>Turns stored events into occurrences (pure: also used to check a change before saving it).</summary>
    internal static List<EventOccurrence> Expand(IReadOnlyList<CalendarEvent> events, DateTimeOffset rangeStart, DateTimeOffset rangeEnd, IRecurrenceExpander recurrence)
    {
        var changed = events.Where(e => e.RecurrenceId is not null)
            .GroupBy(e => (e.CalendarId, e.Uid))
            .ToDictionary(g => g.Key, g => g.ToDictionary(e => e.RecurrenceId!.Value));
        var result = new List<EventOccurrence>();
        foreach (var item in events.Where(e => e.RecurrenceId is null))
        {
            if (item.Status == EventStatus.Cancelled)
            {
                continue;
            }

            if (!item.IsRecurring)
            {
                if (item.Start < rangeEnd && item.End > rangeStart)
                {
                    result.Add(new EventOccurrence(item, item.Start, item.End));
                }

                continue;
            }

            changed.TryGetValue((item.CalendarId, item.Uid), out var overrides);
            foreach (var start in recurrence.Occurrences(item, rangeStart, rangeEnd))
            {
                if (overrides is not null && overrides.ContainsKey(start))
                {
                    continue; // shown from its changed copy below
                }

                result.Add(new EventOccurrence(item, start, start + item.Duration) { RecurrenceId = start });
            }
        }

        // Changed occurrences: shown where they are now, even if their series date is outside the period.
        foreach (var item in changed.Values.SelectMany(d => d.Values))
        {
            if (item.Status != EventStatus.Cancelled && item.Start < rangeEnd && item.End > rangeStart)
            {
                result.Add(new EventOccurrence(item, item.Start, item.End) { RecurrenceId = item.RecurrenceId });
            }
        }

        result.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
        return result;
    }
}

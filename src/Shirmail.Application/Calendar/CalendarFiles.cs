// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Calendar;

namespace Shirmail.Application.Calendar;

/// <summary>Why an .ics file was not imported; the presentation layer says it in the user's language.</summary>
public enum CalendarImportProblem
{
    None,

    /// <summary>The file is not iCalendar, has no event, or is larger than <see cref="CalendarFiles.MaxFileLength"/>.</summary>
    NotACalendar,

    /// <summary>The calendar chosen cannot be written (read only, or removed meanwhile).</summary>
    CalendarNotWritable,
}

/// <summary>
/// What an import did: events added and updated (a series counts once, with its changed dates), events left as they
/// are because the calendar holds a newer version, and how to undo it.
/// </summary>
public sealed record CalendarImportResult(CalendarImportProblem Problem, int Added = 0, int Updated = 0, int Older = 0, EventChange? Change = null);

/// <summary>
/// Calendars in .ics files (iCalendar, RFC 5545), the format every calendar reads and writes: a file of events put
/// into a calendar (an event already there, by its UID, is updated unless it holds a newer version), and a calendar
/// written to a file with its series, changed dates and reminders.
/// </summary>
public sealed partial class CalendarFiles
{
    /// <summary>Largest .ics file read (characters).</summary>
    public const int MaxFileLength = 32 * 1024 * 1024;

    private readonly ICalendarStore _store;
    private readonly ICalendarCodec _codec;
    private readonly ManageEvents _events;
    private readonly TimeProvider _time;
    private readonly ILogger<CalendarFiles> _logger;

    public CalendarFiles(ICalendarStore store, ICalendarCodec codec, ManageEvents events, TimeProvider time, ILogger<CalendarFiles> logger)
    {
        _store = store;
        _codec = codec;
        _events = events;
        _time = time;
        _logger = logger;
    }

    /// <summary>Puts the events of an .ics file (untrusted text) into <paramref name="calendar"/>.</summary>
    public async Task<CalendarImportResult> ImportAsync(CalendarId calendar, string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        var target = (await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => c.Id == calendar);
        if (target is null || target.IsReadOnly)
        {
            return new CalendarImportResult(CalendarImportProblem.CalendarNotWritable);
        }

        if (text.Length > MaxFileLength || _codec.ReadFile(text, calendar) is not { } file)
        {
            return new CalendarImportResult(CalendarImportProblem.NotACalendar);
        }

        int added = 0, updated = 0, older = 0;
        var before = new List<CalendarEvent>();
        var created = new List<CalendarEventId>();
        foreach (var family in file.Events.GroupBy(e => e.Uid, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existing = await _store.ListByUidAsync(calendar, family.Key, cancellationToken).ConfigureAwait(false);
            var changed = false;
            foreach (var item in family)
            {
                var current = existing.FirstOrDefault(e => e.RecurrenceId == item.RecurrenceId);
                if (current is not null && current.Sequence > item.Sequence)
                {
                    older++;
                    continue;
                }

                // Written once started: an import stopped halfway is undone as a whole by the change returned.
                var saved = await _store.SaveEventAsync(
                    item with { CalendarId = calendar, Id = current?.Id ?? default, UpdatedAt = _time.GetUtcNow() },
                    CancellationToken.None).ConfigureAwait(false);
                if (current is null)
                {
                    created.Add(saved.Id);
                }
                else
                {
                    before.Add(current);
                }

                changed = true;
            }

            if (changed)
            {
                if (existing.Count == 0)
                {
                    added++;
                }
                else
                {
                    updated++;
                }
            }
        }

        if (added + updated > 0)
        {
            _events.NotifyChanged();
        }

        LogImported(added, updated, older);
        return new CalendarImportResult(CalendarImportProblem.None, added, updated, older, new EventChange(before, created));
    }

    /// <summary>The .ics text of a calendar: every event, series with their changed and removed dates, reminders included.</summary>
    public async Task<string?> ExportAsync(CalendarId calendar, CancellationToken cancellationToken)
    {
        var events = await _store.ListEventsAsync([calendar], DateTimeOffset.MinValue, DateTimeOffset.MaxValue, cancellationToken).ConfigureAwait(false);
        if (events.Count == 0)
        {
            return null;
        }

        // Each series right before its changed dates, as calendars expect them.
        var ordered = events.GroupBy(e => e.Uid, StringComparer.Ordinal)
            .SelectMany(g => g.OrderBy(e => e.RecurrenceId is not null).ThenBy(e => e.RecurrenceId))
            .ToList();
        LogExported(ordered.Count);
        return _codec.Write(ItipMethod.Store, ordered);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar file imported: {Added} added, {Updated} updated, {Older} older left as they are")]
    private partial void LogImported(int added, int updated, int older);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar written to a file: {Count} events")]
    private partial void LogExported(int count);
}

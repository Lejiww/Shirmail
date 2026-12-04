// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Microsoft.Extensions.Logging;
using Shirmail.Domain.Calendar;

namespace Shirmail.Application.Calendar;

/// <summary>Which events of a series a change applies to.</summary>
public enum EditScope
{
    /// <summary>Only the chosen date (the series keeps the others).</summary>
    ThisOccurrence,

    /// <summary>Every date of the series.</summary>
    WholeSeries,
}

public sealed record EventSaveResult(EventProblem Problem, CalendarEvent? Event)
{
    public bool Saved => Problem == EventProblem.None;
}

/// <summary>
/// What a change replaced, to undo it: the stored events before the change (to save again) and
/// the events the change created (to delete).
/// </summary>
public sealed record EventChange(IReadOnlyList<CalendarEvent> Before, IReadOnlyList<CalendarEventId> Created);

/// <summary>Creating, changing, moving and deleting events, single or in a series, with undo.</summary>
public sealed partial class ManageEvents
{
    private readonly ICalendarStore _store;
    private readonly IRecurrenceExpander _recurrence;
    private readonly TimeProvider _time;
    private readonly ILogger<ManageEvents> _logger;

    public ManageEvents(ICalendarStore store, IRecurrenceExpander recurrence, TimeProvider time, ILogger<ManageEvents> logger)
    {
        _store = store;
        _recurrence = recurrence;
        _time = time;
        _logger = logger;
    }

    /// <summary>Raised after every saved change, so that the views showing events refresh.</summary>
    public event EventHandler? Changed;

    /// <summary>Tells the views that events changed elsewhere (an invitation answered, a reply applied).</summary>
    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Checks then saves a new or changed event (a whole series when it has a recurrence rule).</summary>
    public async Task<(EventSaveResult Result, EventChange? Change)> SaveAsync(CalendarEvent item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        var normalized = item with
        {
            Title = item.Title.Trim(),
            Location = item.Location.Trim(),
            Description = item.Description.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd(),
            RecurrenceRule = string.IsNullOrWhiteSpace(item.RecurrenceRule) ? null : item.RecurrenceRule.Trim(),
            UpdatedAt = _time.GetUtcNow(),
        };
        var problem = await CheckAsync(normalized, cancellationToken).ConfigureAwait(false);
        if (problem != EventProblem.None)
        {
            return (new EventSaveResult(problem, null), null);
        }

        var before = normalized.Id.IsNew ? null : await _store.GetEventAsync(normalized.Id, cancellationToken).ConfigureAwait(false);
        // Every change the participants see raises the version: their calendars then take the update.
        if (before is not null && (before.IsMeeting || normalized.IsMeeting) && before.ChangedForParticipants(normalized))
        {
            normalized = normalized with { Sequence = Math.Max(normalized.Sequence, before.Sequence + 1) };
        }

        var saved = await _store.SaveEventAsync(normalized, cancellationToken).ConfigureAwait(false);
        LogSaved(normalized.Id.IsNew, normalized.IsRecurring);
        Changed?.Invoke(this, EventArgs.Empty);
        return (new EventSaveResult(EventProblem.None, saved), new EventChange(before is null ? [] : [before], before is null ? [saved.Id] : []));
    }

    /// <summary>
    /// Saves an event changed in the editor, opened on <paramref name="occurrence"/>. For a date of a series:
    /// that date only (a changed copy), or the whole series (moved by the same amount as this date, with the
    /// new length and every other field). A series that stops repeating loses its changed dates.
    /// </summary>
    public async Task<(EventSaveResult Result, EventChange? Change)> SaveOccurrenceAsync(EventOccurrence occurrence, CalendarEvent edited, EditScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(edited);
        if (!occurrence.IsPartOfSeries || edited.Id.IsNew)
        {
            return await SaveAsync(edited, cancellationToken).ConfigureAwait(false);
        }

        if (scope == EditScope.ThisOccurrence)
        {
            return occurrence.Event.RecurrenceId is null
                ? await SaveAsync(edited with { Id = default, RecurrenceRule = null, ExceptionDates = [], RecurrenceId = occurrence.RecurrenceId }, cancellationToken).ConfigureAwait(false)
                : await SaveAsync(edited with { RecurrenceRule = null, ExceptionDates = [], RecurrenceId = occurrence.Event.RecurrenceId }, cancellationToken).ConfigureAwait(false);
        }

        var family = await _store.ListByUidAsync(occurrence.Event.CalendarId, occurrence.Event.Uid, cancellationToken).ConfigureAwait(false);
        if (family.FirstOrDefault(e => e.RecurrenceId is null) is not { } series)
        {
            return (new EventSaveResult(EventProblem.CalendarMissing, null), null);
        }

        var start = series.Start + (edited.Start - occurrence.Start);
        var changed = series with
        {
            Title = edited.Title,
            Location = edited.Location,
            Description = edited.Description,
            Reminders = edited.Reminders,
            Status = edited.Status,
            IsAllDay = edited.IsAllDay,
            TimeZone = edited.TimeZone,
            RecurrenceRule = edited.RecurrenceRule,
            Attendees = edited.Attendees,
            Start = start,
            End = start + edited.Duration,
        };
        var (result, change) = await SaveAsync(changed, cancellationToken).ConfigureAwait(false);
        if (!result.Saved || changed.RecurrenceRule is not null || change is null)
        {
            return (result, change);
        }

        var copies = family.Where(e => e.RecurrenceId is not null).ToList();
        foreach (var copy in copies)
        {
            await _store.DeleteEventAsync(copy.Id, cancellationToken).ConfigureAwait(false);
        }

        return (result, change with { Before = [.. change.Before, .. copies] });
    }

    /// <summary>
    /// Gives an occurrence a new start and end (dragged in the calendar). For a series, either this date only
    /// (a changed copy of it is kept) or every date (moved by the same amount, with the new duration).
    /// </summary>
    public async Task<(EventSaveResult Result, EventChange? Change)> MoveAsync(EventOccurrence occurrence, DateTimeOffset start, DateTimeOffset end, EditScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        var item = occurrence.Event;
        if (item.IsAllDay)
        {
            start = new DateTimeOffset(start.UtcDateTime.Date, TimeSpan.Zero);
            end = new DateTimeOffset(end.UtcDateTime.Date, TimeSpan.Zero);
            if (end <= start)
            {
                end = start.AddDays(1);
            }
        }

        if (occurrence.RecurrenceId is { } recurrenceId && item.RecurrenceId is null && scope == EditScope.ThisOccurrence)
        {
            // First change of this date of the series: a copy that replaces it.
            var copy = item with
            {
                Id = default,
                RecurrenceRule = null,
                ExceptionDates = [],
                RecurrenceId = recurrenceId,
                Start = start,
                End = end,
                Sequence = item.IsMeeting ? item.Sequence + 1 : item.Sequence,
            };
            return await SaveAsync(copy, cancellationToken).ConfigureAwait(false);
        }

        if (scope == EditScope.WholeSeries && item.RecurrenceId is not null)
        {
            // A changed date, moved with its whole series: the series moves by the same amount.
            var series = (await _store.ListByUidAsync(item.CalendarId, item.Uid, cancellationToken).ConfigureAwait(false)).FirstOrDefault(e => e.RecurrenceId is null);
            if (series is null)
            {
                return (new EventSaveResult(EventProblem.CalendarMissing, null), null);
            }

            var shift = start - occurrence.Start;
            return await SaveAsync(series with { Start = series.Start + shift, End = series.Start + shift + (end - start) }, cancellationToken).ConfigureAwait(false);
        }

        if (scope == EditScope.WholeSeries && item.IsRecurring)
        {
            var shift = start - occurrence.Start;
            return await SaveAsync(item with { Start = item.Start + shift, End = item.Start + shift + (end - start) }, cancellationToken).ConfigureAwait(false);
        }

        return await SaveAsync(item with { Start = start, End = end }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes an event, a whole series (with its changed dates), or one date of a series.</summary>
    public async Task<EventChange?> DeleteAsync(EventOccurrence occurrence, EditScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        var item = occurrence.Event;
        if (await ReadOnlyAsync(item.CalendarId, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var family = await _store.ListByUidAsync(item.CalendarId, item.Uid, cancellationToken).ConfigureAwait(false);
        if (family.Count == 0)
        {
            // Shown before a synchronization changed it (a new UID given by the server): found again by its row.
            family = await _store.GetEventAsync(item.Id, cancellationToken).ConfigureAwait(false) is { } row
                ? await _store.ListByUidAsync(row.CalendarId, row.Uid, cancellationToken).ConfigureAwait(false)
                : [];
            if (family.Count == 0)
            {
                Changed?.Invoke(this, EventArgs.Empty); // already gone: the calendar is shown again
                return null;
            }

            item = family.FirstOrDefault(e => e.RecurrenceId == item.RecurrenceId) ?? family[0];
        }

        var series = family.FirstOrDefault(e => e.RecurrenceId is null);
        var date = occurrence.RecurrenceId ?? item.RecurrenceId;
        if (scope == EditScope.ThisOccurrence && date is { } removed && series is { IsRecurring: true })
        {
            var before = new List<CalendarEvent> { series };
            if (family.FirstOrDefault(e => e.RecurrenceId == removed) is { } copy)
            {
                before.Add(copy);
                await _store.DeleteEventAsync(copy.Id, cancellationToken).ConfigureAwait(false);
            }

            await _store.SaveEventAsync(series with
            {
                ExceptionDates = [.. series.ExceptionDates, removed],
                Sequence = series.IsMeeting ? series.Sequence + 1 : series.Sequence,
                UpdatedAt = _time.GetUtcNow(),
            }, cancellationToken).ConfigureAwait(false);
            Changed?.Invoke(this, EventArgs.Empty);
            return new EventChange(before, []);
        }

        var deleted = scope == EditScope.WholeSeries || item.IsRecurring ? family : [item];
        foreach (var e in deleted)
        {
            await _store.DeleteEventAsync(e.Id, cancellationToken).ConfigureAwait(false);
        }

        LogDeleted(deleted.Count);
        Changed?.Invoke(this, EventArgs.Empty);
        return new EventChange(deleted, []);
    }

    /// <summary>
    /// Puts back what a change replaced (the "Undo" of the calendar); returns the events put back. A meeting put
    /// back gets a newer version than the one the participants may have received, so that it can be sent again.
    /// </summary>
    public async Task<IReadOnlyList<CalendarEvent>> UndoAsync(EventChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        foreach (var id in change.Created)
        {
            await _store.DeleteEventAsync(id, cancellationToken).ConfigureAwait(false);
        }

        var restored = new List<CalendarEvent>();
        foreach (var item in change.Before)
        {
            // A deleted event comes back with a new local identifier but the same UID.
            var current = await _store.GetEventAsync(item.Id, cancellationToken).ConfigureAwait(false);
            var version = item.IsMeeting ? Math.Max(item.Sequence, current?.Sequence ?? 0) + 1 : item.Sequence;
            restored.Add(await _store.SaveEventAsync((current is null ? item with { Id = default } : item) with { Sequence = version }, cancellationToken).ConfigureAwait(false));
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return restored;
    }

    private async Task<EventProblem> CheckAsync(CalendarEvent item, CancellationToken cancellationToken)
    {
        var problem = item.Validate();
        if (problem != EventProblem.None)
        {
            return problem;
        }

        if (item.RecurrenceRule is { } rule && !_recurrence.IsValid(rule))
        {
            return EventProblem.RecurrenceInvalid;
        }

        var calendars = await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false);
        return calendars.FirstOrDefault(c => c.Id == item.CalendarId) switch
        {
            null => EventProblem.CalendarMissing,
            { IsReadOnly: true } => EventProblem.CalendarReadOnly,
            _ => EventProblem.None,
        };
    }

    private async Task<bool> ReadOnlyAsync(CalendarId id, CancellationToken cancellationToken) =>
        (await _store.ListCalendarsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => c.Id == id) is not { IsReadOnly: false };

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar event saved (new: {IsNew}, series: {IsSeries})")]
    private partial void LogSaved(bool isNew, bool isSeries);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar events deleted: {Count}")]
    private partial void LogDeleted(int count);
}

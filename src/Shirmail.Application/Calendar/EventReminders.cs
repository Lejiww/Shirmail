// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Domain.Calendar;

namespace Shirmail.Application.Calendar;

/// <summary>A reminder to show now: the occurrence it is for, and the time it was due.</summary>
public sealed record DueReminder(EventOccurrence Occurrence, DateTimeOffset At);

/// <summary>Where the reminders were last checked, so that none is shown twice or lost while Shirmail was closed.</summary>
public interface IReminderStateStore
{
    Task<DateTimeOffset?> GetLastCheckAsync(CancellationToken cancellationToken);

    Task SetLastCheckAsync(DateTimeOffset value, CancellationToken cancellationToken);
}

/// <summary>
/// Reminders of the visible calendars, computed locally for every calendar, even offline.
/// Each check returns the reminders due since the previous one; reminders missed while Shirmail was
/// closed are shown once at start-up, as long as their event is not over (at most one day back).
/// When it is told of the changes of the calendars (<see cref="ManageEvents.Changed"/>), the occurrences
/// of the coming weeks are kept between checks instead of being expanded again every time.
/// </summary>
public sealed class EventReminders : IDisposable
{
    /// <summary>Longest reminder offered: so far ahead of an event the reminder may be due.</summary>
    public static readonly TimeSpan MaxReminder = TimeSpan.FromDays(28);

    /// <summary>Missed reminders older than this are not shown at start-up.</summary>
    public static readonly TimeSpan MaxCatchUp = TimeSpan.FromDays(1);

    private readonly CalendarQueries _queries;
    private readonly IReminderStateStore _state;
    private readonly TimeProvider _time;
    /// <summary>Occurrences kept this much beyond what a check needs, so that the next checks reuse them.</summary>
    private static readonly TimeSpan CacheAhead = TimeSpan.FromHours(1);

    /// <summary>Kept occurrences are read again after this time in any case.</summary>
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(15);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _cacheLock = new();
    private readonly bool _canCache;
    private DateTimeOffset? _lastCheck;
    private (DateTimeOffset From, DateTimeOffset To, DateTimeOffset ReadAt, IReadOnlyList<EventOccurrence> Occurrences)? _cache;

    public EventReminders(CalendarQueries queries, IReminderStateStore state, TimeProvider time)
        : this(queries, state, time, null)
    {
    }

    /// <param name="events">When given, its changes empty the kept occurrences; without it, nothing is kept.</param>
    public EventReminders(CalendarQueries queries, IReminderStateStore state, TimeProvider time, ManageEvents? events)
    {
        _queries = queries;
        _state = state;
        _time = time;
        if (events is not null)
        {
            _canCache = true;
            events.Changed += (_, _) => Forget();
        }
    }

    /// <summary>Forgets the kept occurrences (an event changed).</summary>
    public void Forget()
    {
        lock (_cacheLock)
        {
            _cache = null;
        }
    }

    /// <summary>The reminders due since the last check, oldest first; the check is remembered.</summary>
    public async Task<IReadOnlyList<DueReminder>> CheckAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            _lastCheck ??= await _state.GetLastCheckAsync(cancellationToken).ConfigureAwait(false) ?? now;
            var since = _lastCheck.Value < now - MaxCatchUp ? now - MaxCatchUp : _lastCheck.Value;
            var due = since < now ? await DueAsync(since, now, cancellationToken).ConfigureAwait(false) : [];
            _lastCheck = now;
            await _state.SetLastCheckAsync(now, cancellationToken).ConfigureAwait(false);
            return due;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>When the next reminder is due, up to <paramref name="until"/> (null: none by then).</summary>
    public async Task<DateTimeOffset?> NextAsync(DateTimeOffset until, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        DateTimeOffset? next = null;
        foreach (var occurrence in await OccurrencesAsync(now, until + MaxReminder, cancellationToken).ConfigureAwait(false))
        {
            if (occurrence.Event.Status == EventStatus.Cancelled)
            {
                continue;
            }

            foreach (var at in occurrence.Event.Reminders.Select(r => occurrence.Start - r))
            {
                if (at > now && at <= until && !(at >= next))
                {
                    next = at;
                }
            }
        }

        return next;
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>Reminders due in (<paramref name="since"/>, <paramref name="now"/>] whose event is not over.</summary>
    public async Task<IReadOnlyList<DueReminder>> DueAsync(DateTimeOffset since, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // A reminder due now is for an event starting at most MaxReminder later.
        var occurrences = await OccurrencesAsync(since, now + MaxReminder + TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
        var result = new List<DueReminder>();
        foreach (var occurrence in occurrences)
        {
            if (occurrence.End <= now || occurrence.Event.Status == EventStatus.Cancelled || occurrence.Event.Reminders.Count == 0)
            {
                continue;
            }

            // Several reminders of one event due at once: only the latest one is shown.
            var at = occurrence.Event.Reminders
                .Select(r => occurrence.Start - r)
                .Where(t => t > since && t <= now)
                .DefaultIfEmpty(DateTimeOffset.MinValue)
                .Max();
            if (at != DateTimeOffset.MinValue)
            {
                result.Add(new DueReminder(occurrence, at));
            }
        }

        result.Sort((a, b) => a.At.CompareTo(b.At));
        return result;
    }

    /// <summary>The occurrences of [<paramref name="from"/>, <paramref name="to"/>], from those kept when they cover it.</summary>
    private async Task<IReadOnlyList<EventOccurrence>> OccurrencesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        if (!_canCache)
        {
            return await _queries.OccurrencesAsync(from, to, cancellationToken).ConfigureAwait(false);
        }

        var now = _time.GetUtcNow();
        lock (_cacheLock)
        {
            if (_cache is { } kept && kept.From <= from && kept.To >= to && now - kept.ReadAt < CacheLifetime)
            {
                return kept.Occurrences;
            }

            _cache = null;
        }

        var occurrences = await _queries.OccurrencesAsync(from, to + CacheAhead, cancellationToken).ConfigureAwait(false);
        lock (_cacheLock)
        {
            _cache = (from, to + CacheAhead, now, occurrences);
        }

        return occurrences;
    }
}

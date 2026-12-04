// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shirmail.Application.Calendar;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Calendar;

namespace Shirmail.Infrastructure.Storage;

/// <summary>
/// SQLite implementation of <see cref="ICalendarStore"/> (tables <c>calendars</c> and <c>calendar_events</c>),
/// <see cref="IReminderStateStore"/> (table <c>calendar_state</c>) and <see cref="ICalendarSyncStore"/>
/// (tables <c>calendar_changes</c> and <c>calendar_accounts</c>). A change made here and its entry in the queue
/// of changes for the server are written in one transaction.
/// </summary>
public sealed class SqliteCalendarStore : ICalendarStore, IReminderStateStore, ICalendarSyncStore
{
    private const string EventColumns =
        "id, calendar_id, uid, recurrence_id, title, location, description, start_utc, end_utc, all_day, time_zone, rrule, " +
        "exdates_json, reminders_json, status, organizer_json, attendees_json, sequence, updated_at";

    private readonly SqliteDatabase _database;

    public SqliteCalendarStore(SqliteDatabase database) => _database = database;

    public Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<CalendarInfo>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, account_id, name, source, color, visible, read_only, position, remote_url, remote_tag FROM calendars ORDER BY position, id;";
        var result = new List<CalendarInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new CalendarInfo(
                new CalendarId(reader.GetInt64(0)),
                reader.IsDBNull(1) ? null : new AccountId(Guid.Parse(reader.GetString(1))),
                reader.GetString(2),
                (CalendarSource)reader.GetInt32(3))
            {
                Color = reader.GetInt32(4),
                IsVisible = reader.GetInt32(5) != 0,
                IsReadOnly = reader.GetInt32(6) != 0,
                Position = reader.GetInt32(7),
                RemoteUrl = reader.IsDBNull(8) ? null : new Uri(reader.GetString(8)),
                RemoteTag = reader.IsDBNull(9) ? null : reader.GetString(9),
            });
        }

        return result;
    }, cancellationToken);

    public Task<CalendarInfo> SaveCalendarAsync(CalendarInfo calendar, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(calendar);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = calendar.Id.Value == 0
            ? """
              INSERT INTO calendars (account_id, name, source, color, visible, read_only, position, remote_url, remote_tag)
              VALUES ($account, $name, $source, $color, $visible, $readOnly, (SELECT COALESCE(MAX(position), -1) + 1 FROM calendars), $remote, $tag);
              SELECT id, position FROM calendars WHERE id = last_insert_rowid();
              """
            : """
              UPDATE calendars SET account_id = $account, name = $name, source = $source, color = $color, visible = $visible,
                  read_only = $readOnly, position = $position, remote_url = $remote, remote_tag = $tag WHERE id = $id;
              SELECT id, position FROM calendars WHERE id = $id;
              """;
        command.Parameters.AddWithValue("$id", calendar.Id.Value);
        command.Parameters.AddWithValue("$account", calendar.AccountId is { } account ? account.ToString() : DBNull.Value);
        command.Parameters.AddWithValue("$name", calendar.Name);
        command.Parameters.AddWithValue("$source", (int)calendar.Source);
        command.Parameters.AddWithValue("$color", calendar.Color);
        command.Parameters.AddWithValue("$visible", calendar.IsVisible ? 1 : 0);
        command.Parameters.AddWithValue("$readOnly", calendar.IsReadOnly ? 1 : 0);
        command.Parameters.AddWithValue("$position", calendar.Position);
        command.Parameters.AddWithValue("$remote", calendar.RemoteUrl is { } remote ? remote.AbsoluteUri : DBNull.Value);
        command.Parameters.AddWithValue("$tag", (object?)calendar.RemoteTag ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("The calendar to update no longer exists.");
        }

        return calendar with { Id = new CalendarId(reader.GetInt64(0)), Position = reader.GetInt32(1) };
    }, cancellationToken);

    public Task DeleteCalendarAsync(CalendarId id, CancellationToken cancellationToken) => ExecuteAsync("DELETE FROM calendars WHERE id = $id;", id.Value, cancellationToken);

    public Task<IReadOnlyList<CalendarEvent>> ListEventsAsync(IReadOnlyCollection<CalendarId> calendars, DateTimeOffset rangeStart, DateTimeOffset rangeEnd, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<CalendarEvent>>(async () =>
    {
        ArgumentNullException.ThrowIfNull(calendars);
        if (calendars.Count == 0)
        {
            return [];
        }

        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var ids = string.Join(", ", calendars.Select((_, i) => $"$c{i}"));
        command.CommandText = $"""
            SELECT {EventColumns} FROM calendar_events
            WHERE calendar_id IN ({ids})
              AND (rrule IS NOT NULL OR recurrence_id IS NOT NULL OR (start_utc < $to AND end_utc > $from));
            """;
        var index = 0;
        foreach (var calendar in calendars)
        {
            command.Parameters.AddWithValue($"$c{index++}", calendar.Value);
        }

        command.Parameters.AddWithValue("$from", Instant(rangeStart));
        command.Parameters.AddWithValue("$to", Instant(rangeEnd));
        return await ReadEventsAsync(command, cancellationToken);
    }, cancellationToken);

    public Task<CalendarEvent?> GetEventAsync(CalendarEventId id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {EventColumns} FROM calendar_events WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.Value);
        return (await ReadEventsAsync(command, cancellationToken)).FirstOrDefault();
    }, cancellationToken);

    public Task<IReadOnlyList<CalendarEvent>> ListByUidAsync(CalendarId calendar, string uid, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<CalendarEvent>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {EventColumns} FROM calendar_events WHERE calendar_id = $calendar AND uid = $uid ORDER BY recurrence_id IS NOT NULL, recurrence_id;";
        command.Parameters.AddWithValue("$calendar", calendar.Value);
        command.Parameters.AddWithValue("$uid", uid);
        return await ReadEventsAsync(command, cancellationToken);
    }, cancellationToken);

    public Task<CalendarEvent> SaveEventAsync(CalendarEvent item, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(item);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = item.Id.IsNew
            ? """
              INSERT INTO calendar_events (calendar_id, uid, recurrence_id, title, location, description, start_utc, end_utc, all_day, time_zone, rrule,
                  exdates_json, reminders_json, status, organizer_json, attendees_json, sequence, updated_at)
              VALUES ($calendar, $uid, $recurrence, $title, $location, $description, $start, $end, $allDay, $zone, $rrule,
                  $exdates, $reminders, $status, $organizer, $attendees, $sequence, $updated);
              UPDATE calendar_events SET
                  href = (SELECT s.href FROM calendar_events s WHERE s.calendar_id = $calendar AND s.uid = $uid AND s.href IS NOT NULL LIMIT 1),
                  etag = (SELECT s.etag FROM calendar_events s WHERE s.calendar_id = $calendar AND s.uid = $uid AND s.href IS NOT NULL LIMIT 1)
              WHERE id = last_insert_rowid();
              {QueuePut}
              SELECT id FROM calendar_events WHERE calendar_id = $calendar AND uid = $uid AND COALESCE(recurrence_id, '') = COALESCE($recurrence, '');
              """
            : """
              UPDATE calendar_events SET calendar_id = $calendar, uid = $uid, recurrence_id = $recurrence, title = $title, location = $location,
                  description = $description, start_utc = $start, end_utc = $end, all_day = $allDay, time_zone = $zone, rrule = $rrule,
                  exdates_json = $exdates, reminders_json = $reminders, status = $status, organizer_json = $organizer,
                  attendees_json = $attendees, sequence = $sequence, updated_at = $updated
              WHERE id = $id;
              {QueuePut}
              SELECT id FROM calendar_events WHERE id = $id;
              """;
        command.CommandText = command.CommandText.Replace("{QueuePut}", QueuePut, StringComparison.Ordinal);
        Bind(command, item);
        var id = await command.ExecuteScalarAsync(cancellationToken) ?? throw new InvalidOperationException("The event to update no longer exists.");
        await transaction.CommitAsync(cancellationToken);
        return item with { Id = new CalendarEventId(Convert.ToInt64(id, CultureInfo.InvariantCulture)) };
    }, cancellationToken);

    /// <summary>
    /// Deletes an event. In a server calendar, the change is queued: the object is written again when other
    /// events of its series remain, deleted otherwise.
    /// </summary>
    public Task DeleteEventAsync(CalendarEventId id, CancellationToken cancellationToken) => ExecuteAsync(
        """
        INSERT INTO calendar_changes (calendar_id, uid, deleted, href, etag, queued_at)
        SELECT e.calendar_id, e.uid,
               NOT EXISTS (SELECT 1 FROM calendar_events o WHERE o.calendar_id = e.calendar_id AND o.uid = e.uid AND o.id <> e.id),
               e.href, e.etag, strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
        FROM calendar_events e JOIN calendars c ON c.id = e.calendar_id
        WHERE e.id = $id AND c.remote_url IS NOT NULL
        ON CONFLICT (calendar_id, uid) DO UPDATE SET deleted = excluded.deleted,
            href = COALESCE(calendar_changes.href, excluded.href), etag = COALESCE(calendar_changes.etag, excluded.etag);
        DELETE FROM calendar_events WHERE id = $id;
        """,
        id.Value,
        cancellationToken);

    /// <summary>Queues the series of the event just saved, in a server calendar (a change made here).</summary>
    private const string QueuePut = """
        INSERT INTO calendar_changes (calendar_id, uid, deleted, href, etag, queued_at)
        SELECT $calendar, $uid, 0, NULL, NULL, strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
        WHERE EXISTS (SELECT 1 FROM calendars WHERE id = $calendar AND remote_url IS NOT NULL)
        ON CONFLICT (calendar_id, uid) DO UPDATE SET deleted = 0;
        """;

    public Task<CalendarAccountState?> GetAccountStateAsync(AccountId account, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT state, home_url, checked_at FROM calendar_accounts WHERE account_id = $account;";
        command.Parameters.AddWithValue("$account", account.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new CalendarAccountState(account, (CalendarServerState)reader.GetInt32(0), reader.IsDBNull(1) ? null : new Uri(reader.GetString(1)), Parse(reader.GetString(2)))
            : null;
    }, cancellationToken);

    public Task SetAccountStateAsync(CalendarAccountState state, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(state);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO calendar_accounts (account_id, state, home_url, checked_at) VALUES ($account, $state, $home, $checked)
            ON CONFLICT (account_id) DO UPDATE SET state = excluded.state, home_url = excluded.home_url, checked_at = excluded.checked_at;
            """;
        command.Parameters.AddWithValue("$account", state.Account.ToString());
        command.Parameters.AddWithValue("$state", (int)state.State);
        command.Parameters.AddWithValue("$home", state.Home is { } home ? home.AbsoluteUri : DBNull.Value);
        command.Parameters.AddWithValue("$checked", Instant(state.CheckedAt));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    public Task<IReadOnlyList<PendingCalendarChange>> PendingChangesAsync(CalendarId calendar, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<PendingCalendarChange>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, uid, deleted, href, etag FROM calendar_changes WHERE calendar_id = $calendar ORDER BY id;";
        command.Parameters.AddWithValue("$calendar", calendar.Value);
        var result = new List<PendingCalendarChange>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PendingCalendarChange(reader.GetInt64(0), calendar, reader.GetString(1), reader.GetInt32(2) != 0,
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return result;
    }, cancellationToken);

    public Task RemoveChangeAsync(long id, CancellationToken cancellationToken) => ExecuteAsync("DELETE FROM calendar_changes WHERE id = $id;", id, cancellationToken);

    public Task QueueAllAsync(CalendarId calendar, CancellationToken cancellationToken) => ExecuteAsync(
        """
        INSERT INTO calendar_changes (calendar_id, uid, deleted, href, etag, queued_at)
        SELECT DISTINCT calendar_id, uid, 0, NULL, NULL, strftime('%Y-%m-%dT%H:%M:%fZ', 'now') FROM calendar_events WHERE calendar_id = $id
        ON CONFLICT (calendar_id, uid) DO UPDATE SET deleted = 0;
        """,
        calendar.Value,
        cancellationToken);

    public Task<IReadOnlyDictionary<string, string>> ObjectTagsAsync(CalendarId calendar, CancellationToken cancellationToken) => Task.Run<IReadOnlyDictionary<string, string>>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT href, MAX(etag) FROM calendar_events WHERE calendar_id = $calendar AND href IS NOT NULL GROUP BY href;";
        command.Parameters.AddWithValue("$calendar", calendar.Value);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
        }

        return result;
    }, cancellationToken);

    public Task ReplaceObjectAsync(CalendarId calendar, string href, string etag, IReadOnlyList<CalendarEvent> events, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(events);
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var uids = events.Select(e => e.Uid).Distinct(StringComparer.Ordinal).ToList();
        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = $"DELETE FROM calendar_events WHERE calendar_id = $calendar AND (href = $href OR uid IN ({string.Join(", ", uids.Select((_, i) => $"$u{i}"))}));";
            delete.Parameters.AddWithValue("$calendar", calendar.Value);
            delete.Parameters.AddWithValue("$href", href);
            for (var i = 0; i < uids.Count; i++)
            {
                delete.Parameters.AddWithValue($"$u{i}", uids[i]);
            }

            if (uids.Count == 0)
            {
                delete.CommandText = "DELETE FROM calendar_events WHERE calendar_id = $calendar AND href = $href;";
            }

            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var item in events.DistinctBy(e => (e.Uid, e.RecurrenceId)))
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = $"INSERT INTO calendar_events ({EventColumns}, href, etag) VALUES (NULL, $calendar, $uid, $recurrence, $title, $location, $description, $start, $end, $allDay, $zone, $rrule, $exdates, $reminders, $status, $organizer, $attendees, $sequence, $updated, $href, $etag);";
            Bind(insert, item with { CalendarId = calendar });
            insert.Parameters.AddWithValue("$href", href);
            insert.Parameters.AddWithValue("$etag", etag);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task DeleteObjectAsync(CalendarId calendar, string href, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM calendar_events WHERE calendar_id = $calendar AND href = $href;";
        command.Parameters.AddWithValue("$calendar", calendar.Value);
        command.Parameters.AddWithValue("$href", href);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    public Task<(string Href, string? ETag)?> ObjectOfAsync(CalendarId calendar, string uid, CancellationToken cancellationToken) => Task.Run<(string Href, string? ETag)?>(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT href, etag FROM calendar_events WHERE calendar_id = $calendar AND uid = $uid AND href IS NOT NULL LIMIT 1;";
        command.Parameters.AddWithValue("$calendar", calendar.Value);
        command.Parameters.AddWithValue("$uid", uid);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)) : null;
    }, cancellationToken);

    public Task SetObjectAsync(CalendarId calendar, string uid, string href, string? etag, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE calendar_events SET href = $href, etag = $etag WHERE calendar_id = $calendar AND uid = $uid;";
        command.Parameters.AddWithValue("$calendar", calendar.Value);
        command.Parameters.AddWithValue("$uid", uid);
        command.Parameters.AddWithValue("$href", href);
        command.Parameters.AddWithValue("$etag", (object?)etag ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    public Task RenameUidAsync(CalendarId calendar, string uid, string newUid, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE calendar_events SET uid = $new WHERE calendar_id = $calendar AND uid = $uid;
            DELETE FROM calendar_changes WHERE calendar_id = $calendar AND uid = $new
                AND EXISTS (SELECT 1 FROM calendar_changes WHERE calendar_id = $calendar AND uid = $uid);
            UPDATE calendar_changes SET uid = $new WHERE calendar_id = $calendar AND uid = $uid;
            """;
        command.Parameters.AddWithValue("$calendar", calendar.Value);
        command.Parameters.AddWithValue("$uid", uid);
        command.Parameters.AddWithValue("$new", newUid);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task<DateTimeOffset?> GetLastCheckAsync(CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM calendar_state WHERE key = 'reminders.checked';";
        return await command.ExecuteScalarAsync(cancellationToken) is string value ? Parse(value) : (DateTimeOffset?)null;
    }, cancellationToken);

    public Task SetLastCheckAsync(DateTimeOffset value, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO calendar_state (key, value) VALUES ('reminders.checked', $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$value", Instant(value));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }, cancellationToken);

    /// <summary>Runs the statements in one transaction: all of them or none.</summary>
    private Task ExecuteAsync(string sql, long id, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await using var connection = await _database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    private static void Bind(SqliteCommand command, CalendarEvent item)
    {
        command.Parameters.AddWithValue("$id", item.Id.Value);
        command.Parameters.AddWithValue("$calendar", item.CalendarId.Value);
        command.Parameters.AddWithValue("$uid", item.Uid);
        command.Parameters.AddWithValue("$recurrence", item.RecurrenceId is { } recurrence ? Instant(recurrence) : DBNull.Value);
        command.Parameters.AddWithValue("$title", item.Title);
        command.Parameters.AddWithValue("$location", item.Location);
        command.Parameters.AddWithValue("$description", item.Description);
        command.Parameters.AddWithValue("$start", Instant(item.Start));
        command.Parameters.AddWithValue("$end", Instant(item.End));
        command.Parameters.AddWithValue("$allDay", item.IsAllDay ? 1 : 0);
        command.Parameters.AddWithValue("$zone", item.TimeZone);
        command.Parameters.AddWithValue("$rrule", (object?)item.RecurrenceRule ?? DBNull.Value);
        command.Parameters.AddWithValue("$exdates", JsonSerializer.Serialize(item.ExceptionDates.Select(Instant)));
        command.Parameters.AddWithValue("$reminders", JsonSerializer.Serialize(item.Reminders.Select(r => (long)r.TotalSeconds)));
        command.Parameters.AddWithValue("$status", (int)item.Status);
        command.Parameters.AddWithValue("$organizer", item.Organizer is { } organizer ? JsonSerializer.Serialize(Stored.From(organizer)) : DBNull.Value);
        command.Parameters.AddWithValue("$attendees", JsonSerializer.Serialize(item.Attendees.Select(Stored.From)));
        command.Parameters.AddWithValue("$sequence", item.Sequence);
        command.Parameters.AddWithValue("$updated", Instant(item.UpdatedAt));
    }

    private static async Task<IReadOnlyList<CalendarEvent>> ReadEventsAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        var result = new List<CalendarEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new CalendarEvent
            {
                Id = new CalendarEventId(reader.GetInt64(0)),
                CalendarId = new CalendarId(reader.GetInt64(1)),
                Uid = reader.GetString(2),
                RecurrenceId = reader.IsDBNull(3) ? null : Parse(reader.GetString(3)),
                Title = reader.GetString(4),
                Location = reader.GetString(5),
                Description = reader.GetString(6),
                Start = Parse(reader.GetString(7)),
                End = Parse(reader.GetString(8)),
                IsAllDay = reader.GetInt32(9) != 0,
                TimeZone = reader.GetString(10),
                RecurrenceRule = reader.IsDBNull(11) ? null : reader.GetString(11),
                ExceptionDates = [.. (JsonSerializer.Deserialize<List<string>>(reader.GetString(12)) ?? []).Select(Parse)],
                Reminders = [.. (JsonSerializer.Deserialize<List<long>>(reader.GetString(13)) ?? []).Select(s => TimeSpan.FromSeconds(s))],
                Status = (EventStatus)reader.GetInt32(14),
                Organizer = reader.IsDBNull(15) ? null : JsonSerializer.Deserialize<Stored>(reader.GetString(15))?.ToAttendee(),
                Attendees = [.. (JsonSerializer.Deserialize<List<Stored>>(reader.GetString(16)) ?? []).Select(a => a.ToAttendee())],
                Sequence = reader.GetInt32(17),
                UpdatedAt = Parse(reader.GetString(18)),
            });
        }

        return result;
    }

    // Fixed-length UTC text: compares in time order.
    private static string Instant(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Parse(string value) =>
        new(DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal), TimeSpan.Zero);

    private sealed record Stored(string Email, string Name, int Status, int Role, bool Rsvp)
    {
        public static Stored From(Attendee attendee) => new(attendee.Email, attendee.Name, (int)attendee.Status, (int)attendee.Role, attendee.ResponseRequested);

        public Attendee ToAttendee() => new(Email, Name) { Status = (ParticipationStatus)Status, Role = (AttendeeRole)Role, ResponseRequested = Rsvp };
    }
}

-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 29: calendars and events.
-- A calendar of a removed account stays, as a calendar of this computer: its events are never lost silently.
-- Times are ISO 8601 instants in UTC (sortable as text); a whole-day event runs from midnight UTC to midnight UTC.
-- A series has a recurrence rule; a changed date of a series is a row with the same uid and its recurrence_id.

CREATE TABLE calendars (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id  TEXT REFERENCES accounts(id) ON DELETE SET NULL,
    name        TEXT NOT NULL,
    source      INTEGER NOT NULL,
    color       INTEGER NOT NULL DEFAULT 0,
    visible     INTEGER NOT NULL DEFAULT 1,
    read_only   INTEGER NOT NULL DEFAULT 0,
    position    INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE calendar_events (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    calendar_id     INTEGER NOT NULL REFERENCES calendars(id) ON DELETE CASCADE,
    uid             TEXT NOT NULL,
    recurrence_id   TEXT,
    title           TEXT NOT NULL,
    location        TEXT NOT NULL DEFAULT '',
    description     TEXT NOT NULL DEFAULT '',
    start_utc       TEXT NOT NULL,
    end_utc         TEXT NOT NULL,
    all_day         INTEGER NOT NULL DEFAULT 0,
    time_zone       TEXT NOT NULL,
    rrule           TEXT,
    exdates_json    TEXT NOT NULL DEFAULT '[]',
    reminders_json  TEXT NOT NULL DEFAULT '[]',
    status          INTEGER NOT NULL DEFAULT 0,
    organizer_json  TEXT,
    attendees_json  TEXT NOT NULL DEFAULT '[]',
    sequence        INTEGER NOT NULL DEFAULT 0,
    updated_at      TEXT NOT NULL
);

CREATE INDEX calendar_events_range ON calendar_events(calendar_id, start_utc);
CREATE INDEX calendar_events_uid ON calendar_events(calendar_id, uid);
CREATE UNIQUE INDEX calendar_events_occurrence ON calendar_events(calendar_id, uid, COALESCE(recurrence_id, ''));

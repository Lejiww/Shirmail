-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 32: calendars kept in step with a calendar server.
-- A server calendar has its URL and the tag of its last state; an event the href and ETag of its iCalendar
-- object on the server (a series and its changed dates share them). Changes made here wait in
-- calendar_changes until the server accepted them; the result of the search for an account's calendar
-- server is kept in calendar_accounts.

ALTER TABLE calendars ADD COLUMN remote_url TEXT;
ALTER TABLE calendars ADD COLUMN remote_tag TEXT;

ALTER TABLE calendar_events ADD COLUMN href TEXT;
ALTER TABLE calendar_events ADD COLUMN etag TEXT;
CREATE INDEX calendar_events_href ON calendar_events(calendar_id, href);

CREATE TABLE calendar_changes (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    calendar_id  INTEGER NOT NULL REFERENCES calendars(id) ON DELETE CASCADE,
    uid          TEXT NOT NULL,
    deleted      INTEGER NOT NULL DEFAULT 0,
    href         TEXT,
    etag         TEXT,
    queued_at    TEXT NOT NULL,
    UNIQUE (calendar_id, uid)
);

CREATE TABLE calendar_accounts (
    account_id   TEXT PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE,
    state        INTEGER NOT NULL,
    home_url     TEXT,
    checked_at   TEXT NOT NULL
);

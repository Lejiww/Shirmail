-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 30: small values kept by the calendar, such as the last time the
-- reminders were checked, so that a reminder is never shown twice nor lost while Shirmail was closed.

CREATE TABLE calendar_state (
    key   TEXT PRIMARY KEY,
    value TEXT NOT NULL
);

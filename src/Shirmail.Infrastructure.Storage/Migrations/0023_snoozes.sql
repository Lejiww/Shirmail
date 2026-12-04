-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 23: snoozed messages, hidden from their list until a time (on this computer only; the
-- server keeps them where they are). A message deleted or moved takes its snooze with it.

CREATE TABLE snoozes (
    message_id INTEGER PRIMARY KEY REFERENCES messages(id) ON DELETE CASCADE,
    until TEXT NOT NULL
);

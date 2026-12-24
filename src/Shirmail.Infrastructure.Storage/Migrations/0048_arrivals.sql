-- SPDX-License-Identifier: AGPL-3.0-or-later
-- The new messages of the inbox the user was not told about yet, written with the messages themselves: a notification
-- is never lost, whoever read the inbox and even if Shirmail stopped before showing it.
-- uid_next now says up to where a folder was read: it is written again by the next synchronization.

CREATE TABLE arrivals (
    message_id INTEGER PRIMARY KEY REFERENCES messages(id) ON DELETE CASCADE
);

UPDATE folders SET uid_next = 0;

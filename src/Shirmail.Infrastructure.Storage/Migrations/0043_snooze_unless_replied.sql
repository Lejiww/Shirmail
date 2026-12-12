-- SPDX-License-Identifier: AGPL-3.0-or-later
-- A snooze that reminds only if nobody replied: when its time comes and the conversation received a message
-- from someone else since it was set, it is dropped without a reminder. set_at is the latest message known when
-- the snooze was set (messages.id grows with each arrival): what came later has a greater id, whatever the clocks.

ALTER TABLE snoozes ADD COLUMN unless_replied INTEGER NOT NULL DEFAULT 0;
ALTER TABLE snoozes ADD COLUMN set_at INTEGER NOT NULL DEFAULT 0;

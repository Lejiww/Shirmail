-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 15: a message in the outbox can wait before it is sent (time to undo the sending).
-- NULL: send as soon as possible.

ALTER TABLE outbox ADD COLUMN not_before TEXT;

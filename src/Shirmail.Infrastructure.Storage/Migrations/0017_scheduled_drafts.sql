-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 17: a draft can be scheduled ("Send later"). It stays an editable draft until
-- scheduled_at (UTC, ISO 8601), then it is sent like any message. NULL = not scheduled.

ALTER TABLE drafts ADD COLUMN scheduled_at TEXT;

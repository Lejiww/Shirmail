-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Calendar parts of downloaded messages are looked at once in the background (an answer to a meeting
-- is applied to the calendar without opening its message). Those cached before this version are looked
-- at once too: applying an answer again changes nothing.

ALTER TABLE message_contents ADD COLUMN calendar_handled INTEGER NOT NULL DEFAULT 0;

CREATE INDEX message_contents_calendar_unhandled ON message_contents (message_id)
    WHERE calendar IS NOT NULL AND calendar_handled = 0;

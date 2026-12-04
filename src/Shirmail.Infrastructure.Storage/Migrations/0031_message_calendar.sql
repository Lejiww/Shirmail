-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 31: the calendar part of an invitation (iMIP) is kept with the message content, for the
-- reading pane. Cached contents with a calendar file are fetched again to get it.

ALTER TABLE message_contents ADD COLUMN calendar TEXT;

DELETE FROM message_contents
WHERE attachments_json LIKE '%text/calendar%' OR attachments_json LIKE '%application/ics%' OR attachments_json LIKE '%.ics"%';

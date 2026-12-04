-- SPDX-License-Identifier: AGPL-3.0-or-later
-- The UID of the event of an invitation is kept with the message content and indexed, so that the
-- message of a meeting is found by an exact comparison. It is filled here for the cached invitations
-- (lines unfolded, first UID after the first BEGIN:VEVENT). The attachments of a draft are read in their order.

ALTER TABLE message_contents ADD COLUMN calendar_uid TEXT;

CREATE TEMP TABLE invitation_text AS
SELECT message_id, substr(t, instr(t, 'BEGIN:VEVENT')) AS t
FROM (SELECT message_id,
             char(10) || replace(replace(replace(calendar, char(13), ''), char(10) || ' ', ''), char(10) || char(9), '') AS t
      FROM message_contents WHERE calendar IS NOT NULL);

UPDATE message_contents SET calendar_uid = (
    SELECT CASE WHEN p > 0 THEN NULLIF(trim(substr(t, p + 5, instr(substr(t, p + 5) || char(10), char(10)) - 1)), '') END
    FROM (SELECT i.t AS t, instr(i.t, char(10) || 'UID:') AS p FROM invitation_text i WHERE i.message_id = message_contents.message_id))
WHERE calendar IS NOT NULL;

DROP TABLE invitation_text;

CREATE INDEX message_contents_calendar_uid ON message_contents (calendar_uid) WHERE calendar_uid IS NOT NULL;

CREATE INDEX draft_attachments_draft ON draft_attachments (draft_id, position);

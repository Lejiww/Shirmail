-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 6: sanitized HTML of message bodies (NULL for plain-text messages).
-- HTML messages cached before this version only have their text: they are fetched again.

ALTER TABLE message_contents ADD COLUMN html TEXT;
ALTER TABLE message_contents ADD COLUMN blocked_images INTEGER NOT NULL DEFAULT 0;
DELETE FROM message_contents WHERE had_html = 1;

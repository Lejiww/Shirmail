-- SPDX-License-Identifier: AGPL-3.0-or-later
-- The way a message offers to leave its mailing list (List-Unsubscribe), kept with its content so that the
-- reading pane can offer it without asking the server again. Messages cached earlier have none until read again.

ALTER TABLE message_contents ADD COLUMN list_unsubscribe TEXT;
ALTER TABLE message_contents ADD COLUMN one_click_unsubscribe INTEGER NOT NULL DEFAULT 0;

-- SPDX-License-Identifier: AGPL-3.0-or-later
-- The kind of each message (a person, a newsletter, a notification, a mailing list) and the list it came
-- through (List-Id), read from its headers, for the Stacks page. 0 is "not read yet": the messages cached
-- before this version are read again from the server, a bounded number per synchronization.

ALTER TABLE messages ADD COLUMN mail_kind INTEGER NOT NULL DEFAULT 0;
ALTER TABLE messages ADD COLUMN list_id TEXT;

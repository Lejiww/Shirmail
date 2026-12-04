-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 13: conversations. Messages keep their In-Reply-To and References headers and the
-- normalized subject; thread_id groups the messages of one conversation. Until the headers of an
-- older cached message are read again (threaded = 0), it is a conversation of its own.

ALTER TABLE messages ADD COLUMN in_reply_to TEXT;
ALTER TABLE messages ADD COLUMN references_text TEXT;
ALTER TABLE messages ADD COLUMN thread_subject TEXT;
ALTER TABLE messages ADD COLUMN thread_id INTEGER;
ALTER TABLE messages ADD COLUMN threaded INTEGER NOT NULL DEFAULT 0;

UPDATE messages SET thread_id = id;

CREATE INDEX messages_thread ON messages (thread_id);
CREATE INDEX messages_message_id ON messages (message_id);
-- Every Message-ID a message points to (In-Reply-To and References), to find replies stored first.
CREATE TABLE message_refs (
    message_id INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
    ref        TEXT NOT NULL
);
CREATE INDEX message_refs_ref ON message_refs (ref);
CREATE INDEX message_refs_message ON message_refs (message_id);
CREATE INDEX messages_thread_subject ON messages (thread_subject);
CREATE INDEX messages_unthreaded ON messages (folder_id, threaded);

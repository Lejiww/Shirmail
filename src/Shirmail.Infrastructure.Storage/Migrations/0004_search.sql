-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 4: local full-text search (FTS5) over cached messages.
-- rowid of messages_fts = messages.id; kept in sync by triggers.

CREATE VIRTUAL TABLE messages_fts USING fts5(
    subject, sender, recipients, preview, body,
    tokenize = 'unicode61 remove_diacritics 2'
);

INSERT INTO messages_fts (rowid, subject, sender, recipients, preview, body)
SELECT m.id, m.subject, COALESCE(m.from_name, '') || ' ' || COALESCE(m.from_address, ''), m.to_json, m.preview, COALESCE(c.plain_text, '')
FROM messages m LEFT JOIN message_contents c ON c.message_id = m.id;

CREATE TRIGGER messages_fts_insert AFTER INSERT ON messages BEGIN
    INSERT INTO messages_fts (rowid, subject, sender, recipients, preview, body)
    VALUES (new.id, new.subject, COALESCE(new.from_name, '') || ' ' || COALESCE(new.from_address, ''), new.to_json, new.preview, '');
END;

CREATE TRIGGER messages_fts_delete AFTER DELETE ON messages BEGIN
    DELETE FROM messages_fts WHERE rowid = old.id;
END;

CREATE TRIGGER contents_fts_insert AFTER INSERT ON message_contents BEGIN
    UPDATE messages_fts SET body = new.plain_text WHERE rowid = new.message_id;
END;

CREATE TRIGGER contents_fts_update AFTER UPDATE OF plain_text ON message_contents BEGIN
    UPDATE messages_fts SET body = new.plain_text WHERE rowid = new.message_id;
END;

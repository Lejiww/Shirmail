-- SPDX-License-Identifier: AGPL-3.0-or-later
-- The full-text index keeps only its index, not a second copy of the text (contentless FTS5 table):
-- searches only match and read the rowid, the text itself is read from messages and message_contents.
-- A row of a contentless table is changed by deleting and inserting it whole. The index is rebuilt once.

DROP TRIGGER IF EXISTS messages_fts_insert;
DROP TRIGGER IF EXISTS messages_fts_delete;
DROP TRIGGER IF EXISTS contents_fts_insert;
DROP TRIGGER IF EXISTS contents_fts_update;
DROP TABLE IF EXISTS messages_fts_vocab;
DROP TABLE IF EXISTS messages_fts;

CREATE VIRTUAL TABLE messages_fts USING fts5(
    subject, sender, recipients, cc, preview, body,
    content = '', contentless_delete = 1,
    tokenize = 'unicode61 remove_diacritics 2'
);

CREATE VIRTUAL TABLE messages_fts_vocab USING fts5vocab(messages_fts, 'row');

-- The indexed text of a message, as the columns of messages_fts.
CREATE VIEW messages_fts_source (id, subject, sender, recipients, cc, preview, body) AS
SELECT m.id, m.subject, COALESCE(m.from_name, '') || ' ' || COALESCE(m.from_address, ''),
       CASE WHEN json_valid(m.to_json) THEN (SELECT group_concat(COALESCE(json_extract(j.value, '$[0]'), '') || ' ' || COALESCE(json_extract(j.value, '$[1]'), ''), ' ') FROM json_each(m.to_json) j) ELSE '' END,
       CASE WHEN c.cc_json IS NOT NULL AND json_valid(c.cc_json) THEN (SELECT group_concat(COALESCE(json_extract(j.value, '$[0]'), '') || ' ' || COALESCE(json_extract(j.value, '$[1]'), ''), ' ') FROM json_each(c.cc_json) j) ELSE '' END,
       m.preview, COALESCE(c.plain_text, '')
FROM messages m LEFT JOIN message_contents c ON c.message_id = m.id;

INSERT INTO messages_fts (rowid, subject, sender, recipients, cc, preview, body)
SELECT id, subject, sender, recipients, cc, preview, body FROM messages_fts_source;

CREATE TRIGGER messages_fts_insert AFTER INSERT ON messages BEGIN
    INSERT INTO messages_fts (rowid, subject, sender, recipients, cc, preview, body)
    SELECT id, subject, sender, recipients, cc, preview, body FROM messages_fts_source WHERE id = new.id;
END;

CREATE TRIGGER messages_fts_delete AFTER DELETE ON messages BEGIN
    DELETE FROM messages_fts WHERE rowid = old.id;
END;

CREATE TRIGGER contents_fts_insert AFTER INSERT ON message_contents BEGIN
    DELETE FROM messages_fts WHERE rowid = new.message_id;
    INSERT INTO messages_fts (rowid, subject, sender, recipients, cc, preview, body)
    SELECT id, subject, sender, recipients, cc, preview, body FROM messages_fts_source WHERE id = new.message_id;
END;

CREATE TRIGGER contents_fts_update AFTER UPDATE OF plain_text, cc_json ON message_contents BEGIN
    DELETE FROM messages_fts WHERE rowid = new.message_id;
    INSERT INTO messages_fts (rowid, subject, sender, recipients, cc, preview, body)
    SELECT id, subject, sender, recipients, cc, preview, body FROM messages_fts_source WHERE id = new.message_id;
END;

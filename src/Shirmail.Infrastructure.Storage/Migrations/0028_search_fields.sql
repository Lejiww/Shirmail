-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 28: search by field. The full-text index gets a "cc" column (known once
-- the message content is downloaded), and recipients are indexed as "name address" instead of raw
-- JSON (whose keys matched every message). A vocabulary view lists the indexed words, for the
-- wildcards of a search (*maison, ma*son). FTS5 cannot add a column: the index is rebuilt once.

DROP TRIGGER IF EXISTS messages_fts_insert;
DROP TRIGGER IF EXISTS messages_fts_delete;
DROP TRIGGER IF EXISTS contents_fts_insert;
DROP TRIGGER IF EXISTS contents_fts_update;
DROP TABLE IF EXISTS messages_fts;

CREATE VIRTUAL TABLE messages_fts USING fts5(
    subject, sender, recipients, cc, preview, body,
    tokenize = 'unicode61 remove_diacritics 2'
);

CREATE VIRTUAL TABLE messages_fts_vocab USING fts5vocab(messages_fts, 'row');

INSERT INTO messages_fts (rowid, subject, sender, recipients, cc, preview, body)
SELECT m.id, m.subject, COALESCE(m.from_name, '') || ' ' || COALESCE(m.from_address, ''),
       CASE WHEN json_valid(m.to_json) THEN (SELECT group_concat(COALESCE(json_extract(j.value, '$[0]'), '') || ' ' || COALESCE(json_extract(j.value, '$[1]'), ''), ' ') FROM json_each(m.to_json) j) ELSE '' END,
       CASE WHEN json_valid(c.cc_json) THEN (SELECT group_concat(COALESCE(json_extract(j.value, '$[0]'), '') || ' ' || COALESCE(json_extract(j.value, '$[1]'), ''), ' ') FROM json_each(c.cc_json) j) ELSE '' END,
       m.preview, COALESCE(c.plain_text, '')
FROM messages m LEFT JOIN message_contents c ON c.message_id = m.id;

CREATE TRIGGER messages_fts_insert AFTER INSERT ON messages BEGIN
    INSERT INTO messages_fts (rowid, subject, sender, recipients, cc, preview, body)
    VALUES (new.id, new.subject, COALESCE(new.from_name, '') || ' ' || COALESCE(new.from_address, ''),
            CASE WHEN json_valid(new.to_json) THEN (SELECT group_concat(COALESCE(json_extract(j.value, '$[0]'), '') || ' ' || COALESCE(json_extract(j.value, '$[1]'), ''), ' ') FROM json_each(new.to_json) j) ELSE '' END,
            '', new.preview, '');
END;

CREATE TRIGGER messages_fts_delete AFTER DELETE ON messages BEGIN
    DELETE FROM messages_fts WHERE rowid = old.id;
END;

CREATE TRIGGER contents_fts_insert AFTER INSERT ON message_contents BEGIN
    UPDATE messages_fts SET body = new.plain_text,
        cc = CASE WHEN json_valid(new.cc_json) THEN (SELECT group_concat(COALESCE(json_extract(j.value, '$[0]'), '') || ' ' || COALESCE(json_extract(j.value, '$[1]'), ''), ' ') FROM json_each(new.cc_json) j) ELSE '' END
    WHERE rowid = new.message_id;
END;

CREATE TRIGGER contents_fts_update AFTER UPDATE OF plain_text, cc_json ON message_contents BEGIN
    UPDATE messages_fts SET body = new.plain_text,
        cc = CASE WHEN json_valid(new.cc_json) THEN (SELECT group_concat(COALESCE(json_extract(j.value, '$[0]'), '') || ' ' || COALESCE(json_extract(j.value, '$[1]'), ''), ' ') FROM json_each(new.cc_json) j) ELSE '' END
    WHERE rowid = new.message_id;
END;

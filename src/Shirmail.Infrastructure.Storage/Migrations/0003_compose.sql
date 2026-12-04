-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 3: local drafts, outbox and per-account "save sent copy" option.

ALTER TABLE accounts ADD COLUMN save_sent_copy INTEGER NOT NULL DEFAULT 1;

CREATE TABLE drafts (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id      TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    to_text         TEXT NOT NULL,
    cc_text         TEXT NOT NULL,
    bcc_text        TEXT NOT NULL,
    subject         TEXT NOT NULL,
    body            TEXT NOT NULL,
    message_id      TEXT NOT NULL,
    in_reply_to     TEXT,
    references_json TEXT NOT NULL,
    replied_message INTEGER,
    updated_at      TEXT NOT NULL
);

CREATE TABLE draft_attachments (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    draft_id     INTEGER NOT NULL REFERENCES drafts(id) ON DELETE CASCADE,
    position     INTEGER NOT NULL,
    file_name    TEXT NOT NULL,
    content_type TEXT NOT NULL,
    content      BLOB NOT NULL
);

CREATE TABLE outbox (
    id                  INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id          TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    message_id          TEXT NOT NULL UNIQUE,
    subject             TEXT NOT NULL,
    recipients_text     TEXT NOT NULL,
    envelope_from       TEXT NOT NULL,
    envelope_recipients TEXT NOT NULL,
    transport_mime      BLOB NOT NULL,
    archive_mime        BLOB NOT NULL,
    replied_message     INTEGER,
    state               INTEGER NOT NULL,
    attempts            INTEGER NOT NULL DEFAULT 0,
    last_error          TEXT,
    created_at          TEXT NOT NULL
);

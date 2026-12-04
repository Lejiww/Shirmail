-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Shirmail local cache, schema version 1. The server stays the source of truth;
-- no secret is ever stored here.

CREATE TABLE accounts (
    id            TEXT PRIMARY KEY,
    display_name  TEXT NOT NULL,
    email         TEXT NOT NULL,
    user_name     TEXT NOT NULL,
    imap_host     TEXT NOT NULL,
    imap_port     INTEGER NOT NULL,
    imap_security INTEGER NOT NULL,
    imap_pin      TEXT,
    smtp_host     TEXT NOT NULL,
    smtp_port     INTEGER NOT NULL,
    smtp_security INTEGER NOT NULL,
    smtp_pin      TEXT,
    created_at    TEXT NOT NULL
);

CREATE TABLE folders (
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id     TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    path           TEXT NOT NULL,
    name           TEXT NOT NULL,
    delimiter      TEXT,
    role           INTEGER NOT NULL,
    selectable     INTEGER NOT NULL,
    uid_validity   INTEGER NOT NULL DEFAULT 0,
    uid_next       INTEGER NOT NULL DEFAULT 0,
    highest_modseq INTEGER NOT NULL DEFAULT 0,
    total_count    INTEGER NOT NULL DEFAULT 0,
    unread_count   INTEGER NOT NULL DEFAULT 0,
    UNIQUE (account_id, path)
);

CREATE TABLE messages (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    folder_id       INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
    uid             INTEGER NOT NULL,
    uid_validity    INTEGER NOT NULL,
    message_id      TEXT,
    subject         TEXT NOT NULL,
    from_name       TEXT,
    from_address    TEXT,
    to_json         TEXT NOT NULL,
    date_utc        INTEGER NOT NULL,
    preview         TEXT NOT NULL,
    flags           INTEGER NOT NULL,
    has_attachments INTEGER NOT NULL,
    size            INTEGER NOT NULL,
    UNIQUE (folder_id, uid_validity, uid)
);

CREATE INDEX ix_messages_folder_date ON messages (folder_id, date_utc DESC, id DESC);

CREATE TABLE message_contents (
    message_id       INTEGER PRIMARY KEY REFERENCES messages(id) ON DELETE CASCADE,
    plain_text       TEXT NOT NULL,
    had_html         INTEGER NOT NULL,
    cc_json          TEXT NOT NULL,
    attachments_json TEXT NOT NULL,
    fetched_at       TEXT NOT NULL
);

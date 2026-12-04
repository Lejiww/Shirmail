-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 22: rules ("always do this") and automatic clean-up of folders, per account, on this
-- computer, with the journal of what the automatic clean-up did.

CREATE TABLE mail_rules (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id TEXT NOT NULL,
    name TEXT NOT NULL,
    field INTEGER NOT NULL,
    text TEXT NOT NULL,
    action INTEGER NOT NULL,
    folder_id INTEGER,
    enabled INTEGER NOT NULL DEFAULT 1,
    position INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE cleanup_policies (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id TEXT NOT NULL,
    folder_id INTEGER NOT NULL,
    older_than_days INTEGER NOT NULL,
    action INTEGER NOT NULL,
    enabled INTEGER NOT NULL DEFAULT 1,
    last_run TEXT
);

CREATE TABLE cleanup_log (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    at TEXT NOT NULL,
    account_id TEXT NOT NULL,
    folder_id INTEGER NOT NULL,
    action INTEGER NOT NULL,
    count INTEGER NOT NULL
);
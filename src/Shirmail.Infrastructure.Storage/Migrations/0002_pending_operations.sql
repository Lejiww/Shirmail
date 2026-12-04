-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 2: persistent queue of server operations decided offline.

CREATE TABLE pending_operations (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id   TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    kind         INTEGER NOT NULL,
    folder_path  TEXT NOT NULL,
    uid_validity INTEGER NOT NULL,
    uids         TEXT NOT NULL,
    add_flags    INTEGER NOT NULL DEFAULT 0,
    remove_flags INTEGER NOT NULL DEFAULT 0,
    target_path  TEXT,
    payload      BLOB,
    attempts     INTEGER NOT NULL DEFAULT 0,
    last_error   TEXT,
    state        INTEGER NOT NULL DEFAULT 0,
    created_at   TEXT NOT NULL
);

CREATE INDEX ix_pending_operations_account ON pending_operations (account_id, state, id);

-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Rules with any number of conditions (in groups) and of actions: their definition is kept as JSON. The older
-- columns stay filled with the first condition and action, so that a folder removed still disables the rules
-- moving to it; a rule without a definition is read from them.

ALTER TABLE mail_rules ADD COLUMN definition TEXT;

-- The rules' journal: what each rule did to which message, and what its scripts said.
CREATE TABLE rule_log (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    at         TEXT NOT NULL,
    rule_name  TEXT NOT NULL,
    subject    TEXT NOT NULL,
    sender     TEXT NOT NULL,
    kind       INTEGER NOT NULL,
    done       TEXT NOT NULL,
    notes      TEXT NOT NULL
);
CREATE INDEX rule_log_account ON rule_log (account_id, id);

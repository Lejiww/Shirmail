-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Rules, clean-up policies and the clean-up journal belong to their account: they are removed with it.
-- A policy or a journal entry goes with its folder; a rule whose destination folder is removed loses it
-- and is disabled, so that it never acts without a destination. Rows left by accounts or folders removed
-- before this version are purged. The calendars of a removed account stay on this computer:
-- they become local calendars, without their server address nor the changes waiting for that server.

CREATE TABLE mail_rules_new (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    name TEXT NOT NULL,
    field INTEGER NOT NULL,
    text TEXT NOT NULL,
    action INTEGER NOT NULL,
    folder_id INTEGER REFERENCES folders(id) ON DELETE SET NULL,
    enabled INTEGER NOT NULL DEFAULT 1,
    position INTEGER NOT NULL DEFAULT 0
);

INSERT INTO mail_rules_new (id, account_id, name, field, text, action, folder_id, enabled, position)
SELECT r.id, r.account_id, r.name, r.field, r.text, r.action, f.id,
       CASE WHEN r.folder_id IS NOT NULL AND f.id IS NULL THEN 0 ELSE r.enabled END, r.position
FROM mail_rules r
JOIN accounts a ON a.id = r.account_id
LEFT JOIN folders f ON f.id = r.folder_id AND f.account_id = r.account_id;

DROP TABLE mail_rules;
ALTER TABLE mail_rules_new RENAME TO mail_rules;
CREATE INDEX mail_rules_account ON mail_rules (account_id, position);
CREATE INDEX mail_rules_folder ON mail_rules (folder_id);

CREATE TRIGGER mail_rules_folder_removed BEFORE DELETE ON folders BEGIN
    UPDATE mail_rules SET enabled = 0 WHERE folder_id = old.id;
END;

CREATE TABLE cleanup_policies_new (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    folder_id INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
    older_than_days INTEGER NOT NULL,
    action INTEGER NOT NULL,
    enabled INTEGER NOT NULL DEFAULT 1,
    last_run TEXT
);

INSERT INTO cleanup_policies_new (id, account_id, folder_id, older_than_days, action, enabled, last_run)
SELECT p.id, p.account_id, p.folder_id, p.older_than_days, p.action, p.enabled, p.last_run
FROM cleanup_policies p
JOIN folders f ON f.id = p.folder_id AND f.account_id = p.account_id;

DROP TABLE cleanup_policies;
ALTER TABLE cleanup_policies_new RENAME TO cleanup_policies;
CREATE INDEX cleanup_policies_account ON cleanup_policies (account_id);
CREATE INDEX cleanup_policies_folder ON cleanup_policies (folder_id);

CREATE TABLE cleanup_log_new (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    at TEXT NOT NULL,
    account_id TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    folder_id INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
    action INTEGER NOT NULL,
    count INTEGER NOT NULL
);

INSERT INTO cleanup_log_new (id, at, account_id, folder_id, action, count)
SELECT l.id, l.at, l.account_id, l.folder_id, l.action, l.count
FROM cleanup_log l
JOIN folders f ON f.id = l.folder_id AND f.account_id = l.account_id;

DROP TABLE cleanup_log;
ALTER TABLE cleanup_log_new RENAME TO cleanup_log;
CREATE INDEX cleanup_log_account ON cleanup_log (account_id, id);
CREATE INDEX cleanup_log_folder ON cleanup_log (folder_id);

-- Runs before the foreign key clears calendars.account_id.
CREATE TRIGGER calendars_account_removed BEFORE DELETE ON accounts BEGIN
    DELETE FROM calendar_changes WHERE calendar_id IN (SELECT id FROM calendars WHERE account_id = old.id);
    UPDATE calendar_events SET href = NULL, etag = NULL WHERE calendar_id IN (SELECT id FROM calendars WHERE account_id = old.id);
    UPDATE calendars SET source = 0, remote_url = NULL, remote_tag = NULL WHERE account_id = old.id;
END;

-- Calendars already left by a removed account.
DELETE FROM calendar_changes WHERE calendar_id IN (SELECT id FROM calendars WHERE account_id IS NULL);
UPDATE calendar_events SET href = NULL, etag = NULL WHERE calendar_id IN (SELECT id FROM calendars WHERE account_id IS NULL);
UPDATE calendars SET source = 0, remote_url = NULL, remote_tag = NULL WHERE account_id IS NULL;

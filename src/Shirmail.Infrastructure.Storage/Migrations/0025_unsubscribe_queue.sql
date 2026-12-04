-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 25: the background queue of unsubscribes and Trash moves of mailing lists, kept until done so
-- it goes on after the window is closed or Shirmail restarted. Steps: 0 none, 1 pending, 2 done, 3 failed.

CREATE TABLE unsubscribe_queue (
    id               INTEGER PRIMARY KEY,
    batch            TEXT NOT NULL,
    account_id       TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    sender           TEXT NOT NULL,
    title            TEXT NOT NULL,
    list_unsubscribe TEXT,
    one_click        INTEGER NOT NULL,
    mail_subject     TEXT NOT NULL,
    unsubscribe_step INTEGER NOT NULL,
    delete_step      INTEGER NOT NULL,
    attempts         INTEGER NOT NULL DEFAULT 0,
    trashed          INTEGER NOT NULL DEFAULT 0,
    created_at       TEXT NOT NULL
);

CREATE INDEX unsubscribe_queue_batch ON unsubscribe_queue(batch);

-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 20: blocked and allowed senders, on this computer, for every account. pattern is an
-- address in lower case or a domain as '@domain'; a sender is in one list at a time (kind 0 = blocked,
-- 1 = allowed).

CREATE TABLE sender_rules (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    pattern TEXT NOT NULL UNIQUE,
    kind INTEGER NOT NULL,
    added_at TEXT NOT NULL
);

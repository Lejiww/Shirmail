-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 18: ready-made replies (message templates), on this computer only, shared by every
-- account, in the user's order.

CREATE TABLE templates (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    subject TEXT NOT NULL DEFAULT '',
    body TEXT NOT NULL,
    position INTEGER NOT NULL DEFAULT 0,
    updated_at TEXT NOT NULL
);

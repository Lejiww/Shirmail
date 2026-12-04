-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 14: signature of each account (plain text, empty = none) and whether replies and
-- forwards get it too.

ALTER TABLE accounts ADD COLUMN signature TEXT NOT NULL DEFAULT '';
ALTER TABLE accounts ADD COLUMN signature_on_replies INTEGER NOT NULL DEFAULT 1;

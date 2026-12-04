-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 16: how each account is presented: its colour (index in the palette,
-- NULL = chosen from the address), its place in the list (NULL = order of creation) and whether
-- its new mail is notified.

ALTER TABLE accounts ADD COLUMN color INTEGER;
ALTER TABLE accounts ADD COLUMN sort_order INTEGER;
ALTER TABLE accounts ADD COLUMN notify INTEGER NOT NULL DEFAULT 1;

-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 26: the name of an account in the navigation, chosen in its settings
-- (empty = the display name, else the address). It is never sent with a message.

ALTER TABLE accounts ADD COLUMN menu_name TEXT NOT NULL DEFAULT '';

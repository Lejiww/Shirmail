-- SPDX-License-Identifier: AGPL-3.0-or-later
-- The notification settings an account has of its own (JSON); NULL: it uses those shared by all accounts.

ALTER TABLE accounts ADD COLUMN notifications TEXT;

-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 5: accounts signing in with OAuth 2.0 (NULL = password account).
-- Tokens are never stored here: the refresh token lives in the OS credential store.

ALTER TABLE accounts ADD COLUMN oauth_provider INTEGER;

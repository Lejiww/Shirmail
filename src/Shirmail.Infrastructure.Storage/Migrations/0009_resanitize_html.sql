-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 9: discards cached HTML bodies so they are fetched again with the current sanitizer
-- (no invisible borders, newsletter buttons as one-cell tables).

DELETE FROM message_contents WHERE html IS NOT NULL;

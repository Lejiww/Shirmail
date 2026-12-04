-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 8: discards cached HTML bodies so they are fetched again with the current sanitizer
-- (#RRGGBB colours, alternative text for blocked images).

DELETE FROM message_contents WHERE html IS NOT NULL;

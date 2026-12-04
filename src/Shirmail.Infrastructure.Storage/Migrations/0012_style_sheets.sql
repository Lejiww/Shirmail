-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 12: discards cached HTML bodies so they are fetched again with their classes and plain
-- style rules kept by the sanitizer.

DELETE FROM message_contents WHERE html IS NOT NULL;

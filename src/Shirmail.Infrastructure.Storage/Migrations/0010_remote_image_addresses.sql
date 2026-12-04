-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 10: discards cached HTML bodies so they are fetched again with the address of each remote
-- image kept inert (loaded only with consent, checked for tracking pixels).

DELETE FROM message_contents WHERE html IS NOT NULL;

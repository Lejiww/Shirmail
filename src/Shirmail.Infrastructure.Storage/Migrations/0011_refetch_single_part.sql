-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 11: discards every cached body so that the body of a single-part message is fetched again
-- as its section 1, without the headers.

DELETE FROM message_contents;

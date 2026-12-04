-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 34: discards every cached body so that the attachments are listed again, including files
-- without "Content-Disposition: attachment"; the search index keeps the text meanwhile.

DELETE FROM message_contents;

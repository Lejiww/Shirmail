-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 7: formatted body of drafts written in the HTML editor (NULL = plain text).

ALTER TABLE drafts ADD COLUMN html_body TEXT;

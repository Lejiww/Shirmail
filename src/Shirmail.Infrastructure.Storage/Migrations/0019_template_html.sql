-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 19: templates are written in the formatted (WYSIWYG) editor, like messages. html_body
-- holds the formatted text; body keeps the plain text (list preview, search, plain-text messages).
-- NULL = a template written as plain text.

ALTER TABLE templates ADD COLUMN html_body TEXT;

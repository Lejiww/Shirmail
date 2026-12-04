-- SPDX-License-Identifier: AGPL-3.0-or-later
-- The formatted signature of an account (HTML, images inside), next to its text.

ALTER TABLE accounts ADD COLUMN signature_html TEXT NOT NULL DEFAULT '';

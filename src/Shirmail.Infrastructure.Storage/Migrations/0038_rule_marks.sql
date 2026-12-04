-- SPDX-License-Identifier: AGPL-3.0-or-later
-- The last message the rules looked at, per folder, so that they act on new mail
-- only and never again on a message the user put back.

CREATE TABLE rule_marks (
    folder_id    INTEGER PRIMARY KEY REFERENCES folders(id) ON DELETE CASCADE,
    uid_validity INTEGER NOT NULL,
    last_uid     INTEGER NOT NULL
);

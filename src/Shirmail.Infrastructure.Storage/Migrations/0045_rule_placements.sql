-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Where the rules put new mail: the message (its Message-ID, which survives the move to another folder), the
-- folder it was sent to and the rule that sent it there, so that the message says why it is in that folder.

CREATE TABLE rule_placements (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    message_id TEXT NOT NULL,
    folder_id  INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
    rule_name  TEXT NOT NULL,
    at         TEXT NOT NULL
);
CREATE INDEX rule_placements_message ON rule_placements (account_id, message_id);

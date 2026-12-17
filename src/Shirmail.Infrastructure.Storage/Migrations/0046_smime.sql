-- SPDX-License-Identifier: AGPL-3.0-or-later
-- S/MIME. A draft keeps its own choice to sign and encrypt (NULL: the account's defaults), and whether it quotes an
-- encrypted message. A protected message keeps its original bytes in the cache (an encrypted one stays encrypted: its
-- text and attachments are not stored, they are read again when it is shown).

ALTER TABLE drafts ADD COLUMN smime_sign INTEGER NULL;
ALTER TABLE drafts ADD COLUMN smime_encrypt INTEGER NULL;
ALTER TABLE drafts ADD COLUMN quotes_encrypted INTEGER NOT NULL DEFAULT 0;

ALTER TABLE message_contents ADD COLUMN protection INTEGER NOT NULL DEFAULT 0;
ALTER TABLE message_contents ADD COLUMN protected_mime BLOB NULL;

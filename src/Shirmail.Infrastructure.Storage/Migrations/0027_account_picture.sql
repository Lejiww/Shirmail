-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 27: the picture in front of an account's name: 0 = account photo
-- (default), 1 = icon of the domain, 2 = image chosen by the user, 3 = letter on the colour; and
-- whether Gravatar may be asked for the photo of an account without provider sign-in (off).
-- The images themselves are files of the "pictures" folder, never in the database.

ALTER TABLE accounts ADD COLUMN picture INTEGER NOT NULL DEFAULT 0;
ALTER TABLE accounts ADD COLUMN gravatar INTEGER NOT NULL DEFAULT 0;

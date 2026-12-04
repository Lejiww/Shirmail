-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 21: messages found by a search on the server, older than the downloaded window of
-- their folder. They are kept (search, reading, offline afterwards) but stay out of the folder list,
-- the window bounds and the download ahead, so the window keeps no gap. A synchronization that reaches
-- them makes them ordinary messages (outside_window = 0).

ALTER TABLE messages ADD COLUMN outside_window INTEGER NOT NULL DEFAULT 0;

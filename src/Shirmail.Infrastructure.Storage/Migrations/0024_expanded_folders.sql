-- SPDX-License-Identifier: AGPL-3.0-or-later
-- Schema version 24: folders the navigation shows unfolded (their subfolders visible). A folder deleted takes its
-- state with it; a folder renamed keeps it (its row is updated in place).

CREATE TABLE expanded_folders (
    folder_id INTEGER PRIMARY KEY REFERENCES folders(id) ON DELETE CASCADE
);
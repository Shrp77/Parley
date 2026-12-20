-- Migration 014. Upgrades a schema 13 store in place and keeps every row (SPEC.md 9.2).
--
-- When an agent's folder was first found missing by its node, and which folder that was (SPEC.md 14). Stored because a person may
-- come back weeks and many starts of the broker later, and the node that said it is asked again at each.
ALTER TABLE agents ADD COLUMN folder_missing_utc TEXT
    CHECK (folder_missing_utc IS NULL OR unixepoch(folder_missing_utc) IS NOT NULL);
ALTER TABLE agents ADD COLUMN folder_missing_path TEXT
    CHECK ((folder_missing_path IS NULL) = (folder_missing_utc IS NULL));
-- A person's move of the agent's repository, from when they started it until the node reads the agent in another folder or they
-- cancel it. NULL means no move. Columns on the agent's row, as the freeze beside them is and for its reason: a rename carries them
-- and a purge takes them.
ALTER TABLE agents ADD COLUMN moving_utc TEXT
    CHECK (moving_utc IS NULL OR unixepoch(moving_utc) IS NOT NULL);
ALTER TABLE agents ADD COLUMN moving_from TEXT
    CHECK ((moving_from IS NULL) = (moving_utc IS NULL));
-- Whether the freeze that stands is the move's own, and so goes with it. 0 is a freeze the person had made before.
ALTER TABLE agents ADD COLUMN moving_froze INTEGER
    CHECK ((moving_froze IS NULL) = (moving_utc IS NULL) AND (moving_froze IS NULL OR moving_froze IN (0, 1)));

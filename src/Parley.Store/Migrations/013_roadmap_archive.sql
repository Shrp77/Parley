-- Migration 013. Upgrades a schema 12 store in place and keeps every row (SPEC.md 9.2).
--
-- A person may archive a roadmap, restore it, and delete an archived one for good (SPEC.md 5.7). Archiving takes it out of
-- the project's list and changes nothing else; deleting removes it and its items and never a conversation. Only a person
-- writes either column or table.

-- When the person archived it, or nothing. Archiving and restoring do not move the revision, so a restored roadmap reads as
-- it did.
ALTER TABLE roadmaps ADD COLUMN archived_utc TEXT
  CHECK (archived_utc IS NULL OR unixepoch(archived_utc) IS NOT NULL);

-- The numbers of deleted roadmaps. A roadmap's number is never reused (SPEC.md 5.7), because every item's conversation name
-- is derived from it, and a new roadmap's number is one more than the largest a roadmap has had, here or in this table.
CREATE TABLE deleted_roadmap_numbers (
  number       INTEGER PRIMARY KEY CHECK (number >= 1),
  deleted_utc  TEXT    NOT NULL CHECK (unixepoch(deleted_utc) IS NOT NULL)
) STRICT;

-- For a writer that forgets: a deleted roadmap's number is never given to another.
CREATE TRIGGER tr_a_deleted_roadmap_number_is_not_reused
BEFORE INSERT ON roadmaps
WHEN EXISTS (SELECT 1 FROM deleted_roadmap_numbers WHERE number = NEW.number)
BEGIN
  SELECT RAISE(ABORT, 'a deleted roadmap''s number is never used again');
END;

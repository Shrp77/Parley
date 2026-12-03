-- Migration 013. Upgrades a schema 12 store in place and keeps every row (SPEC.md 9.2).
--
-- A person may archive a roadmap, restore it, and delete an archived one for good (SPEC.md 5.7). Archiving takes it out of
-- the project's list and changes nothing else; deleting removes it and its items and never a conversation. Only a person
-- writes either column or table.

-- When the person archived it, or nothing. Archiving and restoring do not move the revision, so a restored roadmap reads as
-- it did.
ALTER TABLE roadmaps ADD COLUMN archived_utc TEXT
  CHECK (archived_utc IS NULL OR unixepoch(archived_utc) IS NOT NULL);

-- Each deleted roadmap's number and identifier. Neither is given out again (SPEC.md 5.7). The number, because every item's
-- conversation name is derived from it. The identifier, because a surface still holding the deleted roadmap open names it by
-- identifier and revision, and a new roadmap at that identifier starts at revision 1 too, so a stale edit, revision or archive
-- would land on it; SQLite gives a rowid table's next row the largest identifier plus one, which a delete of the newest frees.
-- A new roadmap's number and identifier are each one more than the largest a roadmap has had, here or in this table.
CREATE TABLE deleted_roadmaps (
  number       INTEGER PRIMARY KEY CHECK (number >= 1),
  roadmap_id   INTEGER NOT NULL UNIQUE CHECK (roadmap_id >= 1),
  deleted_utc  TEXT    NOT NULL CHECK (unixepoch(deleted_utc) IS NOT NULL)
) STRICT;

-- For a writer that forgets: a deleted roadmap's number or identifier is never given to another.
CREATE TRIGGER tr_a_deleted_roadmap_is_not_reused
BEFORE INSERT ON roadmaps
WHEN EXISTS (SELECT 1 FROM deleted_roadmaps WHERE number = NEW.number OR roadmap_id = NEW.id)
BEGIN
  SELECT RAISE(ABORT, 'a deleted roadmap''s number and identifier are never used again');
END;

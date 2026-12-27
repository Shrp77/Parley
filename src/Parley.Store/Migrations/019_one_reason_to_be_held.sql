-- Migration 019. Upgrades a schema 18 store in place and keeps every row (SPEC.md 9.2).
--
-- Why nothing may start an agent, in one column (SPEC.md 14, feature 079). Until now a person's freeze, one that ended at the
-- broker's next start, a move's and a start still owed were told apart by how four columns stood together.
ALTER TABLE agents ADD COLUMN held_utc TEXT
    CHECK (held_utc IS NULL OR unixepoch(held_utc) IS NOT NULL);
-- person: they stopped it. restart: the safe restart of the broker holds it. move: its repository is being moved.
-- owed: no hold. The last one was lifted and the start it put off has not been asked for yet.
ALTER TABLE agents ADD COLUMN held_for TEXT
    CHECK ((held_for IS NULL) = (held_utc IS NULL)
           AND (held_for IS NULL OR held_for IN ('person', 'restart', 'move', 'owed'))
           AND (held_for IS NOT 'move' OR moving_utc IS NOT NULL));
-- The run of the broker that a safe restart's hold was made under: a later run finds another number, and the hold is over.
ALTER TABLE agents ADD COLUMN held_run TEXT
    CHECK ((held_run IS NOT NULL) = (held_for IS 'restart') AND (held_run IS NULL OR length(held_run) = 36));

-- What a person had frozen is stopped, whether or not they had asked to keep it, so that the update starts nothing by surprise.
-- A freeze under no run is one that a move left when it ended: only the start is owed.
UPDATE agents
   SET held_utc = frozen_utc,
       held_for = CASE
         WHEN moving_froze = 1 THEN 'move'
         WHEN moving_utc IS NULL AND keep_frozen = 0 AND frozen_run IS NULL THEN 'owed'
         ELSE 'person' END
 WHERE frozen_utc IS NOT NULL;

ALTER TABLE agents DROP COLUMN moving_froze;
ALTER TABLE agents DROP COLUMN keep_frozen;
ALTER TABLE agents DROP COLUMN frozen_run;
ALTER TABLE agents DROP COLUMN frozen_utc;

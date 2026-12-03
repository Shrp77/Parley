# Research: Archive, restore and delete a roadmap

## R1. Which migration number

- **Decision**: `013_roadmap_archive.sql`.
- **Rationale**: the migrator applies every script above the store's `user_version` in order. Feature 027 is not
  committed. If this took 014 and 027 later shipped as 013, a store already at 14 would skip 027 for ever. Whatever
  ships first must take the next number; 027's plan moves to 014.
- **Alternatives**: 014 with a gap (rejected: above); waiting for 027 (rejected: the person asked for this now).

## R2. A deleted roadmap's number is never reused

- **Decision**: a table `deleted_roadmaps(number PRIMARY KEY, roadmap_id UNIQUE, deleted_utc)`, written in the
  delete's transaction; a new roadmap's number and identifier are each `MAX` over both tables plus one. The identifier too
  (lens 2): SQLite gives a rowid table's next row the largest id plus one, so a stale page's edit at revision 1 would land
  on a new roadmap that took a deleted one's id.
- **Rationale**: today's `COALESCE(MAX(number), 0) + 1` reuses the number of a deleted newest roadmap, and an item's
  conversation name `rm<n>-<k>` derives from it (§5.7: "never reused"). A trigger refuses a roadmap inserted at a
  deleted number, for a writer that forgets.
- **Alternatives**: SQLite `AUTOINCREMENT` on `number` (rejected: a table rebuild of `roadmaps`); a single high-water
  row (rejected: says less than one row per deleted number, at no saving).

## R3. Archived is a column, not a state machine

- **Decision**: `roadmaps.archived_utc TEXT NULL`. Archiving sets it; restoring clears it. Neither moves `revision`.
- **Rationale**: FR-004 says a restored roadmap reads exactly as before. `revision` is the edit concurrency token; not
  moving it means a surface holding the roadmap still edits it after an archive and restore, which is what restore
  promises. Archive needs the revision the person read (FR-009), so an archive against a roadmap edited since is refused.
- **Alternatives**: bumping the revision (rejected: a restore would then not be "as it was").

## R4. Typed title checked by the broker too

- **Decision**: `delete_roadmap(id, revision, confirm_title)`; refused unless `confirm_title` is the roadmap's title,
  compared ordinally and whole, as every typed name on the surfaces is.
- **Rationale**: the destructive-act rule is otherwise held only by surfaces; a second check where the act happens
  costs one comparison.

## R5. Check records on delete

- **Decision**: delete removes `roadmap_checks` rows for the roadmap (cascading `roadmap_check_asked`) before the
  roadmap. A check whose merge is unsent is never sent. The surfaces name such checks before the title is typed.
- **Rationale**: `roadmap_checks.roadmap_id` has no `ON DELETE` action, so the roadmap cannot be deleted under it; and
  refusing would let an unanswered check hold a roadmap undeletable (spec Assumptions).

## R6. Proposal matching

- **Decision**: no new broker code for showing matches: the surfaces match a proposal's hint against `roadmaps()`,
  which now leaves archived ones out. `confirm_proposal` refuses an archived target.

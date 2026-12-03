# Research: Project coordinator (scope 1)

## R1. Where the coordinator is kept

- **Decision**: in the project's broker store, migration 012, one row at most.
- **Rationale**: the broker reads it when the merge is due, with no console open (FR-011), inside the transaction that
  closed the last request. `project.json` is the broker's address and settings, written through `ProjectFolder.Commit`
  by surfaces; reading it inside a store transaction would mix a file read into a write lock.
- **Alternatives**: `project.json` (rejected above); `settings.json` (per browser, wrong scope).

## R2. What sends the merge

- **Decision**: the broker, in the transaction that closes the last request it waits on: an agent's Result, the
  person's close of a request (`close_request`), or a withdrawal (retire or purge) of an agent asked.
- **Rationale**: FR-011. The same shape as a Result's to-dos (feature 045): opened in the Result's transaction, and a
  merge that cannot be opened is recorded and never costs the Result.
- **Alternatives**: the console on its refresh (depends on a console being open); a timer (nothing times out).

## R3. Whose words, and what the person saw

- **Decision**: the surface builds the merge's opening words when the person sends the check (today's
  `MergeModel.Words` without the answers) and shows them. The broker stores them with the check and, at merge time,
  appends each answer quoted (`Quoting.Of`'s format) and, when merged early, the agents that have not answered. The
  Request is from the person's seat, with responder `parley-merge`, so the transcript can say it was sent for the
  person when the answers were in.
- **Rationale**: the person authorised exactly those words. FR-016 (owner, option A) accepts the answers being quoted
  unseen.
- **Alternatives**: the broker composing the opening itself (the person would not have seen it); re-reading the
  roadmap at merge time (the items could have been edited since; the person saw the ones they saw).

## R4. Which answers count

- **Decision**: the answers are Results to the person in the check's conversation, from the agents asked, written by an
  agent (never a broker notice), in order, as the Merge page quotes today. An agent waits on nothing once its request
  is closed (by a Result or by the person) or once it is retired or purged.
- **Rationale**: matches the Merge page and FR-007.

## R5. Coordinator retired, purged, frozen

- **Decision**: retiring or purging clears the coordinator in the same transaction (FR-014). Freezing does not: the
  merge Request is opened and waits as any request to a frozen agent. Reinstating does not restore it.
- **Rationale**: a retired agent cannot be sent a Request; a frozen one can.

## R6. No coordinator when the merge is due

- **Decision**: nothing is sent. The check row says `due` with problem `no coordinator`, and the Merge page and the
  roadmap page say "Ready to merge" with the reason and offer the manual merge.
- **Rationale**: FR-012. Derived from the check row; no notice table.

## R7. The terminal

- **Decision**: the terminal gains *Ask the agents how it stands* on a roadmap (the check, with the merge switch and
  the words shown), *Merge the answers* (manual, coordinator picked first, and Merge now) and, on an agent's row,
  *Make coordinator* / *Stop being coordinator*.
- **Rationale**: `DriftTests` requires every operator operation on both surfaces, and the check was already a gap.

## R8. Migration number

- **Decision**: 012. Feature 027 (not committed) moves to 013; CLAUDE.md's note is updated.

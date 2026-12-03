# Feature Specification: Archive, restore and delete a roadmap

**Feature Branch**: `048-archive-roadmaps`
**Created**: 2026-12-03
**Status**: Draft
**Input**: The person, in exchange #97 and #98 (conversation `retire-old-roadmap`): "I updated a roadmap but hit the
wrong button - now I have two roadmaps and no way to retire the old one." Then: "a retired roadmap becomes archived.
An archived roadmap can be permanently deleted or restored."

## Why

When the person confirms a proposal they choose whether it revises an existing roadmap or becomes a new one. Choosing
"new" by mistake leaves two roadmaps. Today nothing takes one away: a confirmed roadmap can only be edited, retention
never removes one (SPEC.md §9.4), and it cannot be emptied, because a roadmap keeps at least one item (§5.7). The
person is left with a roadmap they did not mean to have, in the list they work from, forever.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Archive a roadmap I no longer want (Priority: P1)

The person has two roadmaps, one of them a mistake or finished with. They archive it. It leaves the project's list of
roadmaps, so the list shows only the roadmaps they work from. Nothing else changes: its items' conversations stay, and
any work in them goes on.

**Why this priority**: This is the person's problem as reported. Archiving alone fixes it, and it cannot lose anything.

**Independent Test**: Confirm two roadmaps in a project, archive one from the terminal and from the web console, and
see that the list shows only the other while every conversation the archived one's items began is still listed and
readable.

**Acceptance Scenarios**:

1. **Given** a project with two roadmaps, **When** the person archives one, **Then** the project's list of roadmaps
   shows only the other, and the archived one is under *Archived*.
2. **Given** an archived roadmap whose item had a conversation with open work, **When** the person opens that
   conversation, **Then** it is there as it was, its exchanges still open and answerable.
3. **Given** a roadmap the person is looking at, **When** they choose Archive, **Then** they are told in one or two
   sentences what archiving does and that it can be undone, and nothing changes until they confirm.
4. **Given** a roadmap changed by another surface since this one read it, **When** the person archives it here,
   **Then** archiving is refused, saying it changed, as an edit is refused.

---

### User Story 2 - Restore an archived roadmap (Priority: P2)

The person archived a roadmap and wants it back. They open the Archived list and restore it. It returns to the
project's list exactly as it was: its title, its items in order, removed items still marked removed, its revision and
its items' conversations.

**Why this priority**: Archiving must be safe to try. Restoring is what makes it so.

**Independent Test**: Archive a roadmap, restore it, and compare what the roadmap shows before and after: nothing
differs but the record that it was archived and restored.

**Acceptance Scenarios**:

1. **Given** an archived roadmap, **When** the person restores it, **Then** it is back in the project's list and every
   item reads the same state it would have read had it never been archived.
2. **Given** a waiting proposal whose title names an archived roadmap, **When** the roadmap is restored, **Then** the
   proposal is shown with that roadmap as its match again.

---

### User Story 3 - Delete an archived roadmap for good (Priority: P3)

The person is sure they will never want an archived roadmap again. They delete it. The roadmap and its items are gone
for good. The conversations its items began are not: they stay, as ordinary conversations.

**Why this priority**: The person asked for it, and it keeps the Archived list from growing for ever, but archiving
already solves the reported problem.

**Independent Test**: Archive a roadmap whose items began two conversations, delete it with its title typed, and see
that no list shows the roadmap while both conversations are still there and readable.

**Acceptance Scenarios**:

1. **Given** an archived roadmap, **When** the person chooses Delete, **Then** they are told what is deleted and what
   is kept, and must type the roadmap's title before anything is deleted.
2. **Given** a roadmap that is not archived, **When** anybody asks to delete it, **Then** it is refused, saying to
   archive it first.
3. **Given** a deleted roadmap whose number was 4, **When** the person confirms a new roadmap, **Then** it is not
   given number 4, and no new item's conversation name is one the deleted roadmap had.

### Edge Cases

- **A proposal names an archived roadmap.** A waiting proposal whose title matches only an archived roadmap is shown
  with no match, as if no roadmap had that title. The person cannot confirm any proposal as a revision of an archived
  roadmap; the broker refuses it, saying to restore the roadmap first. Archiving supersedes, declines or tells nothing
  to any proposal.
- **A roadmap check is under way.** A check on a roadmap that is then archived goes on: its Requests are ordinary
  Requests, its answers arrive, and its merge is sent to the coordinator when nothing is waited on, as before. An
  archived roadmap offers no new check.
- **A check waits to merge and the roadmap is deleted.** Deleting removes the roadmap's record of its checks, so a merge
  not yet sent is never sent. The description before the typed name says so, naming each such check's conversation.
  The conversations and every answer in them stay.
- **Starting an item of an archived roadmap.** Not offered. An item's conversation that already exists is opened as any
  conversation is.
- **Editing an archived roadmap.** Refused, saying to restore it first. An archived roadmap is shown read-only.
- **Archiving twice, restoring a roadmap that is not archived, deleting one already deleted.** Each is refused with a
  sentence, and changes nothing.
- **An item never started when its roadmap is deleted.** Its reserved conversation name is released with it. Because
  roadmap numbers are never reused, no later item is derived the same name.
- **Two surfaces at once.** One archives while the other edits, restores or deletes: the second is refused, as two
  edits are today, and the person is told the roadmap changed.
- **An agent.** No agent operation reads, archives, restores or deletes a roadmap, and the facilitator cannot either.
  Archiving and deleting tell no agent anything; agents never read roadmaps.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The person MUST be able to archive a confirmed roadmap from the terminal and from the web console.
- **FR-002**: An archived roadmap MUST NOT appear in the project's list of roadmaps, and MUST appear in a separate
  list of archived roadmaps, reachable from that list, with when it was archived.
- **FR-003**: Archiving MUST change nothing but the roadmap's archived state: no item, no conversation, no exchange,
  no proposal and no roadmap check.
- **FR-004**: The person MUST be able to restore an archived roadmap, after which it MUST read exactly as it would
  have had it never been archived.
- **FR-005**: The person MUST be able to permanently delete an archived roadmap, and only an archived one.
- **FR-006**: Deleting MUST require a description of what is deleted and what is kept, and the roadmap's title typed
  by the person, before anything is deleted.
- **FR-007**: Deleting MUST remove the roadmap, its items, their needs, their reservations of conversation names and
  its record of roadmap checks, and MUST NOT remove, close or change any conversation, exchange, message or file.
- **FR-008**: A roadmap's number MUST never be reused, deleted or not.
- **FR-009**: Archiving, restoring and deleting MUST each be refused when the roadmap changed since the surface read
  it, as an edit is.
- **FR-010**: An archived roadmap MUST be refused as the target of a revision, as the subject of a new roadmap check,
  and for editing; each refusal MUST say to restore it first.
- **FR-011**: A waiting proposal MUST be shown with a match only to roadmaps that are not archived.
- **FR-012**: These MUST be operator operations only (SPEC.md §10.2). No agent operation and no act of the facilitator
  may archive, restore, delete or read one.
- **FR-013**: Retention MUST NOT remove an archived roadmap; only the person's delete does.
- **FR-014**: An archived roadmap MUST be readable read-only, its items' states derived as for any roadmap, so the
  person can decide whether to restore or delete it.
- **FR-015**: Archiving and restoring MUST be one act each, needing no typed name, because each is undone by the
  other. Deleting is the only destructive act.

### Key Entities

- **Roadmap**: gains an archived state, with when it was archived. Archived or not, it keeps its number, title,
  revision and items.
- **Roadmap check record**: unchanged by archiving; removed with its roadmap on delete. The conversation it was sent in
  is never removed.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A person with a roadmap they did not mean to have can take it out of their list in under a minute, on
  either surface, without reading any documentation.
- **SC-002**: Archiving then restoring a roadmap leaves every item's state and every conversation exactly as before:
  zero differences in what either surface shows.
- **SC-003**: Deleting a roadmap removes zero conversations, exchanges, messages or files.
- **SC-004**: No agent can tell that a roadmap was archived, restored or deleted: nothing it collects or reads changes.

## Assumptions

These are defaults chosen in writing this spec. Each is the owner's to change at `/speckit-clarify`.

- *Retire* and *archive* are one act; the surfaces call it **Archive**.
- Archiving needs a confirm but no typed name, because Restore undoes it. Only Delete takes a typed name.
- Deleting abandons a check's unsent merge rather than being refused until it is sent, because an unanswered check
  could otherwise hold a roadmap undeletable. The person is told before typing the name.
- An archived roadmap is invisible to proposals' title matching, so a proposal can never revise it by accident; to
  revise it the person restores it first.
- An archived roadmap's never-started items keep their reserved names until delete, so restoring loses nothing.
- This needs a schema migration. It takes 013: the migrator applies scripts above a store's version in order, so
  whichever ships first must take the next number. Feature 027 (session-owned delivery, not committed) moves to 014
  (research.md R1).
- It changes SPEC.md §5.7 (a roadmap may be archived, restored and deleted), §9.4 ("Roadmaps are not pruned" stays
  true; delete is the person's act), and §10.2 (three operations, and `roadmaps()` lists archived ones apart).
- Both surfaces bind the new operations (`DriftTests`); deleting follows the destructive-act rule (description plus
  typed name) and every action has its door (`EveryActionHasADoorTests`).
- Ordering against other work is the owner's: the person answered whether archived roadmaps can come back, not when
  this is built.

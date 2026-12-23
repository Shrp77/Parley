# Feature Specification: The .parley folder

**Feature Branch**: `072-parley-folder`
**Created**: 2026-12-22
**Status**: Draft
**Input**: Exchanges #108 and #109 in project `all-agents`. The person approved: "it should be in a `.parley` folder - where
everything that is parley related should be placed", text and fetched files both, committed, with fetched files kept out
of git.

## Why

A repository's standing instructions (`CLAUDE.md`, or `AGENTS.md`) load into every session, and the person is shrinking
each one to 8 KB or less. The Peers section Parley writes there measured 3.4 to 4 KB in three repositories, half the
budget, and most of it is the roster of peers, which `parley_agents` returns whenever an agent asks. A peer's own words
about what it owns also sit in another repository's standing instructions today, read as instruction on every turn.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - The standing instructions stay small (Priority: P1)

A person enrols a repository with Parley. Its `CLAUDE.md` gains one short line that points to `.parley/peers.md`, and the
Parley guidance an agent needs lives in that file. However many peers the project has, the line and the file stay the same
size.

**Why this priority**: it is what the person asked for, and the reason for the feature.

**Independent Test**: enrol a repository in a project of ten agents; `CLAUDE.md` grows by one line of at most 200 bytes,
and `.parley/peers.md` exists, holds no peer's name or ownership line, and is at most 1.2 KB.

**Acceptance Scenarios**:

1. **Given** a repository with no Parley text, **When** it is enrolled, **Then** its standing instructions gain exactly the
   pointer line, and `.parley/peers.md` and `.parley/files/.gitignore` are written.
2. **Given** an enrolled repository, **When** a new agent joins the project, **Then** neither file changes.
3. **Given** an agent working in an enrolled repository, **When** it is about to send or answer a Parley request, **Then**
   both the pointer line and Parley's own server instructions tell it to read `.parley/peers.md`.

---

### User Story 2 - A repository enrolled before moves over (Priority: P1)

A repository already has a `## Peers` section in `CLAUDE.md`, with the roster and perhaps lines the project added itself
(which document wins in a conflict, which boundaries are still open). Running `/parley:write-peers` moves it, as only an
agent reading the lines can tell a project's line from a roster line; enrolling again leaves it and says to run the
command. The move: the project's own lines go to `.parley/peers.md` unchanged, the roster lines are dropped, and the section in
`CLAUDE.md` becomes the pointer line.

**Why this priority**: every repository enrolled today has the old section; without the move nothing shrinks.

**Independent Test**: a `CLAUDE.md` holding the old frame, three roster lines and one line the project added; after the
move `CLAUDE.md` holds the pointer line where the section was and nothing else changed, and `.parley/peers.md` holds the
new frame and the project's line.

**Acceptance Scenarios**:

1. **Given** the old section with the enrolment placeholder only, **When** it is moved, **Then** no line is carried
   across and the section becomes the pointer line.
2. **Given** a line in the old section that is neither the frame, a roster line nor the placeholder, **When** it is moved,
   **Then** it is carried into `.parley/peers.md` word for word, and the person is shown which lines were carried.
3. **Given** the move has run once, **When** it runs again, **Then** nothing changes.

---

### User Story 3 - Fetched files have a home (Priority: P2)

An agent is sent a file. It fetches it without naming a destination, and the file lands in `.parley/files/`, which git
ignores. To keep it, the agent copies it where it belongs, a deliberate act.

**Why this priority**: the person asked for it; today every fetch must name a destination and a careless one ends up
committed.

**Independent Test**: fetch a placed file with no destination; it is written to `.parley/files/<name>`, and
`git status` does not list it.

**Acceptance Scenarios**:

1. **Given** no destination, **When** an agent fetches a file, **Then** it is written to `.parley/files/` under its placed
   name, creating the folder if it is missing.
2. **Given** a destination anywhere in `.parley/` other than `.parley/files/`, **When** an agent fetches a file there,
   **Then** the fetch is refused and writes nothing.
3. **Given** a destination elsewhere in the repository, **When** an agent fetches a file there, **Then** it behaves as
   today.

### Edge Cases

- `.parley` exists as a file, or as a link to somewhere outside the repository: nothing is written through it, and the
  refusal says why.
- `.parley/peers.md` was edited by hand: a refresh keeps the lines it cannot place and shows them to the person rather than
  dropping them.
- The repository uses `AGENTS.md`, not `CLAUDE.md`: the pointer line goes there.
- The repository's own `.gitignore` already ignores `.parley/` entirely: `.parley/peers.md` is then not committed; Parley
  says so and leaves the repository's choice alone.
- A fetched file's name already exists in `.parley/files/`: as today, it is not written over unless replacing was asked.
- A repository that is withdrawn from Parley: as today, withdrawing writes no repository file (SPEC.md §4.1.2), so
  `.parley/` and the pointer line stay until the person removes them.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Enrolment MUST write `.parley/peers.md`, `.parley/files/.gitignore` and one pointer line in the repository's
  standing instructions file, and nothing else into the repository beyond what it writes today outside `CLAUDE.md`.
- **FR-002**: The pointer line MUST be at most 200 bytes, MUST name `.parley/peers.md`, and MUST NOT be an include that
  loads the file into every session.
- **FR-003**: `.parley/peers.md` MUST hold the same frame in every repository: that peers are reached through Parley and
  `parley_agents` lists them and what each says it owns; that only a request's text and its result cross between
  repositories; how to read an exchange by number or find one by words; how to hand over and fetch a file; and not to guess
  at or edit other repositories, but to ask. It MUST NOT hold the roster.
- **FR-004**: The frame MUST be one text, written identically by enrolment and by `/parley:write-peers`.
- **FR-005**: Lines a project added to its Peers text MUST survive every refresh and every move word for word.
- **FR-006**: A repository's existing `## Peers` section MUST be moved as in User Story 2 by `/parley:write-peers`, and
  the move MUST be idempotent. Enrolment MUST leave such a section as it found it and say to run the command.
- **FR-007**: Parley's server instructions MUST tell an agent to read `.parley/peers.md` before it sends or answers a
  request, within the part of the instructions every client shows.
- **FR-008**: `.parley/files/.gitignore` MUST make git ignore everything in `.parley/files/` but itself, and nothing
  outside that folder (the person chose it in exchange #109, so the rule travels with the folder).
- **FR-009**: A fetch with no destination MUST write to `.parley/files/`, under the placed file's name.
- **FR-010**: A fetch MUST be refused, writing nothing, for any destination in `.parley/` outside `.parley/files/`, with
  the same refusal as the other folders a fetch may not write into.
- **FR-011**: Nothing Parley writes in `.parley/` may follow a link out of the repository.
- **FR-012**: `.mcp.json` MUST stay at the repository root, and no file describing the machine or project membership may be
  written into `.parley/`.
- **FR-013**: `SPEC.md`, the plugin's commands and README, and `docs/` MUST describe the folder, the pointer line and the
  fetch default, and nothing may still say the roster is written into the standing instructions.

### Key Entities

- **Pointer line**: one line in the standing instructions naming `.parley/peers.md`.
- **Peers file** (`.parley/peers.md`): the frame plus the project's own lines; committed.
- **Files folder** (`.parley/files/`): where fetches land by default; its own `.gitignore` keeps its files out of git.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In a repository enrolled after this change, Parley adds at most 200 bytes to the standing instructions,
  whatever the number of peers (today 1.3 KB plus about 100 to 300 bytes a peer).
- **SC-002**: After the move, each of the three repositories measured in exchange #108 has at least 3 KB more room in its
  standing instructions.
- **SC-003**: No peer's own words appear in any repository's standing instructions or Peers file.
- **SC-004**: A file fetched with no destination never appears in `git status`.
- **SC-005**: Every line a project added to its Peers section before the move is present, unchanged, after it.

## Assumptions

- Agents read a file the standing instructions name when the instruction tells them when to; the server instructions
  repeat the pointer so an agent that skipped the line still hears it.
- `.parley/peers.md` is committed, as the Peers section in `CLAUDE.md` is today (the person's answer in exchange #109).
- Fetched files stay out of git rather than going through Git LFS (the person agreed in exchange #109): a shared file is a
  hand-off, and committing it would keep it in the history and could publish another repository's file.
- Claude Code reads `.mcp.json` only at the repository root, so it cannot move.
- The roster is still available on demand through `parley_agents`, which says what each agent claims to own.
- After it ships, the agent that asked in exchange #108 is told the version, so repositories know to run `/parley:write-peers`
  again.

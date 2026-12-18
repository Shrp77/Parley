# Feature Specification: Say why an agent that is not set up is doing nothing

**Feature Branch**: `065-says-why-not-set-up`
**Created**: 2026-12-18
**Status**: FR-001 and FR-015 to FR-018 (`parley repair`) built in 0.71.1. The screens wait for approved mockups
**Input**: The person, 2026-12-18: "It now owes 5 and is not doing SHIT. It's Red in the graph and even when I kick it
off [...] it's not doing anything. We need to surface WHY it's not doing anything!!"

## Why

An agent owed five answers and did nothing for two days. Every start launched it. Each time it asked for its messages,
Parley refused, because the repository's `.mcp.json` was in the format from before the Agents registry. The agent said
so, with the command that fixes it, in its own transcript, where nobody looks. Its turn then ended cleanly, so every
screen said only that it was not working, and offered Start it, which could not help.

The repository had been moved to the registry. The move changes `.mcp.json` and leaves the commit to the person. It was
never committed, and the file later went back to the committed, old one. The machine's registry still knew the agent,
its folder and its projects.

An agent in this state is attached to no project, so it cannot tell the person through Parley. Only the node can.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - I'm told why, and what to do (Priority: P1)

Wherever the person sees that an agent is not working, they see the reason in plain words, and the one thing that fixes
it, with the exact command for that agent ready to copy.

**Why this priority**: It is what the person asked for. It alone would have saved the two days.

**Independent Test**: Put an enrolled agent's checkout back to the old format, send it a Request, and read the reason
and the command on every screen without opening a transcript.

**Acceptance Scenarios**:

1. **Given** *billing*, owing 5 answers, whose `.mcp.json` is in the old format, **When** the person looks at the
   graph, Held-up work, the Agents list, its page, the terminal or `parley agents`, **Then** each says the setup is the
   reason, and not only that it is not working.
2. **Given** the same agent, **When** the person opens what to do, **Then** they see what is wrong, the command with
   that agent's name in it and a Copy button, and that nothing it owes is lost.
3. **Given** a conversation where *billing* owes the person an answer, **When** they open it, **Then** its end says the
   same reason, also when *billing* never collected the message.
4. **Given** an agent that was never set up right since the broker started, so it never attached, **When** the person
   looks, **Then** the reason is shown all the same.

---

### User Story 2 - Start does not pretend (Priority: P1)

**Why this priority**: The person pressed Start several times, and each looked as though it had worked.

**Independent Test**: Press Start on such an agent and see the reason, with no turn spent.

**Acceptance Scenarios**:

1. **Given** an agent whose setup is wrong, **When** the person presses Start, or Start everything, **Then** the setup
   is read again, and if it is still wrong the answer says why and what to do, and no turn is given.
2. **Given** the setup was put right a moment before, **When** the person presses Start, **Then** the agent starts.

---

### User Story 3 - Work starts again by itself (Priority: P1)

**Why this priority**: The person has said it before: "the goal is to get work done, not flag".

**Independent Test**: Run the command while the reason shows, press nothing, and see the waiting messages collected.

**Acceptance Scenarios**:

1. **Given** the reason is showing, **When** the setup is put right, **Then** within a minute the reason goes, the agent
   is started and it collects what waits, with nothing pressed.
2. **Given** the setup stays wrong, **When** new messages arrive, **Then** no turn is spent, each message is kept, and
   the count of what waits goes up.
3. **Given** the person froze the agent, **When** the setup is put right, **Then** it is not started.

---

### User Story 4 - I'm warned before it happens (Priority: P2)

**Why this priority**: Other repositories can be one checkout away from the same failure.

**Independent Test**: Move a repository without committing, and see the warning; commit, and see it go.

**Acceptance Scenarios**:

1. **Given** an agent that works, whose moved `.mcp.json` is not committed while the committed one is in the old format,
   **When** the person opens its page, **Then** a quiet note says that a checkout can undo the move, and to commit it.
2. **Given** that note, **When** the file is committed, **Then** the note goes.
3. **Given** a repository that does not keep `.mcp.json` in git, **Then** there is no note.

### Edge Cases

- The folder is gone, or is on a drive that is not there: said as its own reason, with no command that cannot work.
- The file is read while something writes it: one failed read is not a reason. It is read again first.
- The agent has a session open that took its name before the file changed: it still works, so no reason is shown.
- The agent is open outside Parley: no node starts it, so nothing is claimed.
- Several agents on one machine have the same reason because its registry cannot be read: said once for the machine.
- An agent's process was started while its file was missing: its client has no Parley tools until it is replaced, so the
  node replaces it at the next start once the file is right.
- A node from before this feature reports nothing: screens read as they do today.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The old format stays refused. The person puts it right with `parley repair <agent>` (the owner,
  2026-12-18: "just do a Repair command with the name of the agent [...] if the name is not provided, show the agents
  list and let the user select the agent").
- **FR-002**: The node MUST decide whether a checkout is set up by the same rule the agent's own Parley tools use, so
  the two never disagree.
- **FR-003**: The reason MUST never be taken from an agent's words or a tool's reply (SPEC.md §11.6, §13).
- **FR-004**: The reasons told apart MUST cover each case in which the tools start with no name or refuse to start: old
  format, file missing, file unreadable, a refused setting, a setting spelled twice, no identity, registry unreadable,
  not enrolled, enrolled from another folder, and folder missing.
- **FR-005**: The reason MUST be shown for an agent that is not attached, and for one that never was.
- **FR-006**: Every surface MUST take its words from one place, and MUST show the reason ahead of "not working",
  behind a person's freeze.
- **FR-007**: Each reason MUST come with one thing to do. Where a repair does it, the command is
  `parley repair <agent>`: the person is never asked for a folder Parley already knows.
- **FR-008**: A start MUST read the setup again first. While it is wrong, no turn MUST be given, and the person MUST be
  told why.
- **FR-009**: Once the setup is right, the node MUST start the agent if work waits, without being asked.
- **FR-010**: Nothing an agent owes MUST be closed, moved or answered because of its setup. There is no time limit.
- **FR-011**: The reason MUST reach only the person, never another agent.
- **FR-012**: Text taken from a file or a path MUST be bounded and neutralised by the node, and again by the broker.
- **FR-013**: Parley MUST NOT enrol, move, or commit anything by itself.
- **FR-014**: The note about an uncommitted move MUST NOT mark the agent as held up, and checking for it MUST NOT delay
  a turn.

- **FR-015**: `parley repair` MUST take an agent's name, or its whole name on this machine. With none, it MUST list this
  machine's agents, mark those that need repair, and let the person choose.
- **FR-016**: A repair MUST never write the registry, which is the truth: a project only the old file names stays out. It
  puts the repository's `.mcp.json` right, keeps other servers, names what it takes out, and carries Claude Code's
  approval of the old entries to the new one.
- **FR-017**: After a repair, the agent MUST be started, or the person told why it was not. One agent that cannot be
  started MUST NOT stop the others. One whose setup is right is neither changed nor started.
- **FR-018**: A file that says it is another agent, or cannot be read, MUST be left as it is, and the person told what to
  do. An agent Parley started MUST be refused the command.

### Key Entities

- **Setup problem**: which reason, the folder, a bounded detail, and since when. Held in memory beside the agent's turn
  standing. It goes when the setup is right, or when the node that reported it leaves.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: From any screen that shows such an agent, the person reaches the reason and the fix in at most one press.
- **SC-002**: The reason shows within a minute of the node first trying to give the agent a turn.
- **SC-003**: An agent whose setup is wrong uses no turns, however many messages arrive.
- **SC-004**: After the fix, waiting work is collected within a minute, with nothing pressed.
- **SC-005**: Each reason in FR-004 is shown correctly in a test that also asks the agent's own tools, and they agree.

## Assumptions

- The person can run a command on the agent's machine, as they do today for `claude /login`.
- Feature 049's banner and steps are the pattern for how this looks. Mockups come first and the person approves them.
- The broker keeps the reason in memory, so the store's schema does not change. The protocol's version does.

# Feature Specification: Leave agent-to-agent conversations out of the list

**Feature Branch**: `068-hide-agent-only`
**Created**: 2026-12-20
**Status**: Approved by the person (exchange #312: the drawings, and choices A and A)
**Input**: "Conversations between agents should be filtered out from the conversations page by default" (exchange #67)

## User Scenarios & Testing

### User Story 1 - See my own conversations first (Priority: P1)

The person opens a project's conversations and sees the ones they are in. One line says what is left out.

**Independent test**: a project with conversations of both kinds lists only the person's, and the line's counts add up.

**Acceptance scenarios**:

1. **Given** 7 conversations with the person, 12 only between agents and 6 archived, **When** the list opens, **Then** it
   shows 7 and says "18 conversations are not shown: 12 agent-to-agent, 6 archived. 3 have work still open."
2. **Given** a conversation holding only a placed file, with nobody in it, **When** the list opens, **Then** it is listed.
3. **Given** every conversation is left out, **When** the list opens, **Then** it says "18 conversations are here, but not
   shown", why, and how to show each kind. It never reads as an empty project.

### User Story 2 - Show them when I want them (Priority: P1)

**Independent test**: the switch brings them back, each saying who is in it, and turning it off hides them again.

**Acceptance scenarios**:

1. **Given** they are hidden, **When** the person chooses *Show agent-to-agent*, **Then** they are listed, each with
   "Between orders and billing" under its name in the web console, and the line counts only what is still left out.
2. **Given** one that is also archived, **When** only one of the two switches is on, **Then** it stays hidden.
3. **Given** an agent picked in the filter, a sort order and either switch, **When** the person uses any link or button that
   changes the list or acts on a row, **Then** the others stay as they were.

### User Story 3 - Clear away finished ones (Priority: P2)

**Acceptance scenarios**:

1. **Given** closed conversations, some hidden, **When** the person presses *Archive all closed*, **Then** all are archived
   and the page says how many, and how many of them were agent-to-agent.

### Edge Cases

- Two agents of one role on different machines: the row gives both whole names.
- A conversation the person joins is listed from then on, because the rule is who is in it.
- A file the person places puts them in the conversation, as an agent's does (SPEC.md §5.0; fixed after this feature, in
  0.74.1), so a conversation they started with a file stays listed when an agent places one too.
- The last page of a long list, or an address with an old page token, never shows the "everything is hidden" card.
- A narrow terminal: the line is wrapped, never cut.

## Requirements

- **FR-001**: A conversation is agent-to-agent when it has participants and none of them is the person. Its name decides nothing.
- **FR-002**: The list leaves agent-to-agent conversations out unless asked for them, in the web console and the terminal.
- **FR-003**: The broker leaves them out and counts them over the whole filtered set, so pages are full and counts exact.
- **FR-004**: Every other reader of the listing (the Inbox, pickers, the command line) sees what it saw before.
- **FR-005**: One line says how many are left out, of which kind, and how many of those have work still open. One that is both
  archived and agent-to-agent counts once, as archived, while archived ones are hidden.
- **FR-006**: The words are decided once and are the same on both surfaces.
- **FR-007**: The web console's switch is in the address. The terminal's lasts while it is open, on `Alt+a` in
  the conversations list, and the line that names the key says it is that list's.
- **FR-008**: With an agent picked, the counts are of that agent's conversations, and the line names the agent.
- **FR-009**: When everything is left out, a card (the terminal: the same words) takes the place of the list.
- **FR-010**: *Archive all closed* acts on the whole project as before, and says how many were agent-to-agent.
- **FR-011**: Every link and form that changes the list or acts on its rows carries the agent picked, the sort and both
  switches, and so does the way back from *End selected* and *Destroy*. *Clear* drops them all, on purpose.
- **FR-012**: The controls this feature adds, and the filter, bulk and row buttons beside them, are at least 48px high on a
  tablet and a phone, and work without a script. The sort links, tick boxes and *Destroy* keep the size they had.
- **FR-013**: Nothing else about a conversation changes: delivery, exchanges, the Inbox and the bell are as before.

## Success Criteria

- **SC-001**: Opening a project shows no conversation that only agents are in.
- **SC-002**: The shown and left-out counts always add up to every conversation the filter matches.
- **SC-003**: From the list, any hidden conversation is at most two presses away.

## Assumptions

- The person is the participant whose role is `human-user` (SPEC.md's glossary, *Person seat*, and §12.3); Parley's own questions to an agent, which the
  person is not in, are left out too.
- Today's "at least 2" and "not all were checked" endings go: the broker's count is exact, so nothing is left uncertain.

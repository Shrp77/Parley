# Feature Specification: Find in all projects

**Feature Branch**: `084-find`
**Created**: 2026-12-30
**Status**: The drawings were approved on 2026-12-30 (exchange #492)
**Input**: The person, 2026-12-30: "there needs to be a cross project find that also takes the exchange number as that's what you give me."
**Builds on**: the form `alpha#351` for another project's exchange (0.85.3).

The person's three decisions: the field is in the top bar of every page; exactly one match is marked and never opened by itself; the
person's own searches are not recorded.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Go to an exchange by its number (Priority: P1)

An agent writes "exchange #351". The person types 351 in *Find in all projects* on whatever page they are on, sees every project that has
an exchange with that number, and opens the right one.

**Independent Test**: with three projects that each have an exchange #351, the number alone leads to each of them.

**Acceptance Scenarios**:

1. **Given** several projects have the number, **Then** all are listed: what waits on the person first, then open ones, then the newest, and none is marked.
2. **Given** `alpha#351`, **Then** only alpha is asked, and its exchange is marked, so that Enter opens it.
3. **Given** exactly one match and every project has answered, **Then** it is marked and not opened.
4. **Given** a project that does not answer, **Then** it is named, it can be asked again, and nothing says that the number does not exist.
5. **Given** a line, **When** it is opened, **Then** the conversation opens at that exchange.

### User Story 2 - Find something by words (Priority: P2)

The person remembers a word. They type it and see the conversations, the agents and the messages that have it, in all projects.

**Acceptance Scenarios**:

1. **Given** a word in the messages of two projects, **Then** both are listed with the words around it, the newest first.
2. **Given** a project too large to be read at once, **Then** the page says how far back it looked and offers to look further.
3. **Given** nothing was found and older messages were not read, **Then** the page says "Nothing found so far", and never that there is nothing.

### User Story 3 - Find from inside a conversation, on a phone, and in the terminal (Priority: P2)

**Acceptance Scenarios**:

1. **Given** a phone, **When** the person presses the icon, **Then** the search has the whole screen, and Back closes it.
2. **Given** words in *Find in this conversation*, **Then** one line under it takes them to all projects.
3. **Given** the terminal, **When** F9 is pressed in any pane, **Then** the same search opens with the same order and the same sentences.

### Edge Cases

- No project; one project; a number too large; zero or a minus; a `#` with a name that is no project of this computer.
- Text that holds markup, control characters or characters that turn the writing direction, in a message, a name or the search itself.
- A new word typed before the last answer came. An answer that comes while a finger is on the list.
- An exchange in an archived conversation, in one between agents only, in one that was deleted.
- A browser without scripts.

## Requirements *(mandatory)*

- **FR-001**: The search is on every page with a top bar, always under the name *Find in all projects*.
- **FR-002**: `351`, `#351`, `exchange 351` and `exchange #351` mean that number in every project; `alpha#351` means it in alpha alone, in any letter case; several numbers are taken in the order typed. Anything else is words.
- **FR-003**: A number is found whoever takes part, archived or not. Its line says the project, the conversation, the two sides, the time, the first words and how it stands.
- **FR-004**: Order for a number: waiting on the person, open, the rest; in each the newest first.
- **FR-005**: Nothing opens by itself. Exactly one match is marked, once every project that was asked has answered.
- **FR-006**: Words find names of conversations, names of agents and messages. Every word must occur. At most 200 characters and eight different words.
- **FR-007**: All projects are asked at the same time. One that has not answered in five seconds is named, with a way to ask it again. The others are shown as they come.
- **FR-008**: A plain "no" is said only when every project was asked and everything was read. Otherwise the text says what is missing.
- **FR-009**: The page says how far back each project was read, and reads further when asked. Going on starts where reading stopped, not at the last match.
- **FR-010**: Finding changes nothing: no message is marked as read or delivered, no exchange is touched, and nothing is recorded.
- **FR-011**: An agent cannot use it. What an agent may read stays as it is.
- **FR-012**: Text from others is drawn as plain text with its unsafe characters replaced.
- **FR-013**: Everything works without scripts, as a page with an address that can be kept.
- **FR-014**: `/` and Ctrl+K go to the field. `/` can be turned off in Settings. Neither does anything while a dialog is open.
- **FR-015**: Usable by keyboard and by a screen reader, at 360 px and up, light and dark, with 48 px targets on a tablet and a phone.
- **FR-016**: The terminal has the same search on F9.
- **FR-017**: How an exchange stands is said in the same words in the message, in the search and in the terminal.

## Success Criteria *(mandatory)*

- **SC-001**: From any page, an exchange whose number is known is open in at most three presses after typing it.
- **SC-002**: With one of four projects not answering, the other three are shown in under one second.
- **SC-003**: While the person types, no agent waits more than a third of a second for a search.
- **SC-004**: At 1440, 820, 390 and 360 px nothing is wider than the screen.

## Assumptions

- *Find in this conversation* stays as it is.
- A conversation that was deleted can't be found; the page says so.
- Text of placed files is not searched.
- The command line gets no search: the console and the terminal are where a person reads conversations.

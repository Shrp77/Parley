# Feature Specification: A page that takes the person through adding a computer

**Feature Branch**: `083-add-computer`
**Created**: 2026-12-29
**Status**: The drawings were approved on 2026-12-29 (exchange #489)
**Input**: The person, 2026-12-29: "An "Add Computer" button which opens up the instructions (or better yet takes the user through a
wizard?) to add a computer to Parley?" Then: a step for the agent type; nothing asked before it is known why; Antigravity's rules must
not assume a language; connect with one command.
**Builds on**: the Computers page (feature 081) and `parley connect` (feature 082).

In these documents **devbox** is the computer Parley's broker runs on, and **laptop** the one that is added.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Add a computer, one step at a time (Priority: P1)

On Computers the person presses *Add a computer*. The page asks which kind of computer it is, the projects and the agent types, then says
what to type, on which computer, and how to see that it worked. It sees by itself that the new computer has arrived.

**Independent Test**: with only the page's words and two computers, an agent of the second one is in a project of the first.

**Acceptance Scenarios**:

1. **Given** any step, **When** the page is loaded again or opened on another device, **Then** it is the same step with the same choices.
2. **Given** SSH is off on devbox, **When** the person turns it on, **Then** step 3 says so within some seconds, and does not go on by itself.
3. **Given** the last step, **When** an agent of a computer that was not connected at step 1 registers, **Then** the page names the
   computer, the agent and its project.
4. **Given** nothing arrives for two minutes, **Then** the page gives what to check, in order, and goes on looking.
5. **Given** no script, **Then** every step can still be done.

### User Story 2 - Let an Antigravity agent do its work (Priority: P2)

The person ticked Antigravity. The page writes the lines for its settings file from the folder and the commands they chose.

**Acceptance Scenarios**:

1. **Given** nothing chosen, **Then** no command that builds or tests is allowed, and the page says what follows from that.
2. **Given** *Something else* holds a sign or a program that could run anything, **Then** none of that text is used, and the page says why.
3. **Given** a Mac or Linux, **Then** no rule for commands is written, because none was ever tried there.

### User Story 3 - The person reads the page on another device (Priority: P2)

They save the steps as a text file, or send them from a phone, and open them on the new computer.

### Edge Cases

- A link somebody else wrote puts a command, an option or a line break in a field.
- No project yet; one whose broker does not answer; an account whose name SSH would not take.
- A new computer that is connected while its agent is held by its setup, or stopped on a permission.
- A computer Parley knew before that wakes while the person adds another: the page asks whether it is the one, and keeps the steps.
- A link that gives another account or computer than devbox's own: the page and the file ask whether it is devbox before the command.
- A Mac or Linux where a program started at sign-in does not find the agent's: the sign-in entry holds the terminal's folders.

## Requirements *(mandatory)*

- **FR-001**: Computers has *Add a computer*, a page command, with one computer, with many and with none.
- **FR-002**: Everything chosen is in the address. Nothing is stored, no step changes anything, and no secret is in the address.
- **FR-003**: Every value from the address is checked before it is drawn. One that is not taken leads to the step that asks for it, with the reason.
- **FR-004**: Each command says which computer it is for, in words. Only the chosen system's commands are drawn.
- **FR-005**: No port of Parley is shown, and nothing opens one.
- **FR-006**: The page never asks for a password, and says where one is typed.
- **FR-007**: Parley never writes Antigravity's settings. The page gives lines to paste, written as valid JSON.
- **FR-007a**: The page says how to allow Parley's tools in Claude Code, before the first repository is added. Parley never writes its settings.
- **FR-008**: A rule for commands always ends in the part that keeps a second command out.
- **FR-009**: The sentences of `parley connect` that the page explains are the command's own, held once.
- **FR-010**: The steps can be had as a plain text file with the same words.
- **FR-011**: Usable at 360 px and up, by keyboard and by a screen reader, light and dark.

## Success Criteria *(mandatory)*

- **SC-001**: Somebody who has never used SSH can add a computer without leaving the page's words.
- **SC-002**: Across every step and system, no field of the address can change a command beyond the value it stands for.
- **SC-003**: At 1440, 820, 390 and 360 px nothing is wider than the screen.

## Assumptions

- The terminal gets no copy of this: it is a guide and no operation, and every command in it can be typed without it.
- A computer counts as connected when Parley there can start one of its agents. A computer with no agent is not known to the broker.

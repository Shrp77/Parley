# Feature Specification: A repository that moved

**Feature Branch**: `067-moved-folder`
**Created**: 2026-12-20
**Status**: Draft. Mockups come first, and the person approves them before anything is built
**Input**: The person, 2026-12-19: "You describe a preemptive move starting in Parley. If that is the case, we should
freeze and make the move as fast / feasible as possible, including notifying the user when it's safe to move the folder.
The most likely scenario is that the user moves the folder and then comes back to parley (maybe days or weeks later) and
things aren't working. So we need proper messaging to the user around that." To the proposal of both parts: "Both, after
this PR".

## Why

A person moves a repository's folder and thinks no more of it. Weeks later they come back to Parley and an agent is not
working. Today one of two things has happened. Either the agent was retired when work came for it, so its work is flagged
and a person has to reinstate it, start it, and work out why. Or nothing has come for it yet, and no screen says anything.

A person who plans ahead fares little better: they freeze the agent, watch for it to stop, move the folder, enrol it and
unfreeze it, in that order, from a guide.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - I come back and Parley tells me (Priority: P1)

The person moved a folder some time ago. They open Parley and see that the agent's folder is not where it was, since
when, what waits for it, and the command that puts it right.

**Why this priority**: The person called it the most likely case.

**Independent Test**: Move an enrolled agent's folder with nothing waiting for it, and read the reason and the command on
each screen. Send it a message and see the message kept and counted.

**Acceptance Scenarios**:

1. **Given** *billing*, whose folder was moved and which nobody has written to since, **When** the person opens the web
   console, the terminal or `parley agents`, **Then** it says the folder is not where it was, where that was, and when
   Parley first found it missing.
2. **Given** the same agent with 3 messages waiting, **When** the person opens what to do, **Then** they see that nothing
   is lost, how many wait, and `parley enroll .` to copy and run in the folder where the repository is now.
3. **Given** the folder was deleted on purpose, **When** the person reads the same steps, **Then** they are told to
   retire the agent, with the way to do it.
4. **Given** the machine or Parley was restarted since, **When** the person looks, **Then** the time shown is still when
   the folder was first found missing.
5. **Given** the folder is on a drive that is not connected, **When** the drive is connected, **Then** the message goes
   and the agent works, with nothing pressed.

---

### User Story 2 - One command and it works again (Priority: P1)

**Why this priority**: Being told is worth little if putting it right takes four steps.

**Independent Test**: With messages waiting for an agent whose folder moved, run `parley enroll .` in the new folder,
press nothing, and see them collected.

**Acceptance Scenarios**:

1. **Given** the message is showing and 3 messages wait, **When** the person runs `parley enroll .` in the new folder,
   **Then** within a minute the message goes, the agent starts there and collects all 3.
2. **Given** the person had frozen the agent, **When** they run the command, **Then** it stays frozen.
3. **Given** an agent of several projects, **When** the person runs the command once, **Then** it works in all of them.

---

### User Story 3 - I want to move it, safely (Priority: P2)

The person chooses **Move this repository** on the agent's page or its terminal row. Parley stops the agent without
cutting its turn short, says when the folder can be moved, and shows the command to run afterwards.

**Why this priority**: It is for the person who plans ahead, which is the less likely case.

**Independent Test**: Choose the action while the agent is in a turn, wait to be told it is safe, move the folder, run
the command, and see the agent working from the new folder.

**Acceptance Scenarios**:

1. **Given** an agent in a turn, **When** the person starts a move, **Then** they see that Parley is waiting for the turn
   to end, and nothing new starts the agent in any project.
2. **Given** the agent's process has ended and no session of it is open, **Then** the page says it is safe to move the
   folder now, and shows the command for the new folder.
3. **Given** a session the person opened themselves, **When** a move is under way, **Then** it asks them to close that
   session, and does not say it is safe until it has gone.
4. **Given** it is safe, **When** the person has moved the folder and run the command, **Then** the move ends by itself,
   the agent is unfrozen and starts in the new folder if work waits.
5. **Given** a move at any step, **When** the person cancels it, **Then** the agent is as it was before the move.
6. **Given** a move is under way, **When** the person closes the page, restarts the machine, or opens another screen,
   **Then** the move still stands and every screen says which step it is at.

### Edge Cases

- The person already froze the agent: it stays frozen after a move, and after a cancelled one.
- The folder was copied and the old one is still there: the enrol refuses, as today, and the steps say to delete the old
  folder first.
- The person moves the folder before it is safe. A Mac or Linux allows it. The move goes on and ends in the same way.
- The move is cancelled after the folder was moved: the agent is let go, and User Story 1's message takes over.
- The folder is missing during a move: that is expected, so it is not shown as a problem.
- The agent is renamed, or added to a project, while a move is under way.
- One of the agent's projects can't be reached: it is named, and the page does not say it is safe while the agent could
  still be started from there.
- The agent is retired or purged during a move: the move ends.
- Several agents on one machine lost their folders together, because the folder above them moved: one message names them
  all, and each needs the command in its own folder.
- The folder is there but can't be opened: said as today, and never as moved.
- The agent's turn does not end for a long time: the page says since when. Nothing times out.
- The repository goes to another machine: not a move. The steps say so in one line.

## Requirements *(mandatory)*

### Functional Requirements

**A folder that is missing**

- **FR-001**: Parley MUST NOT retire an agent because its folder is missing. Only a person retires an agent.
- **FR-002**: It MUST look for every enrolled agent's folder by itself, whether or not work has come for the agent.
- **FR-003**: An agent whose folder is missing MUST be held: not started, no turn spent, and nothing it owes closed,
  moved, answered or refused. New messages MUST be accepted and kept.
- **FR-004**: Each screen that says why an agent is not working MUST say that the folder is not where it was, the folder
  Parley looked in, since when, and how many messages wait. The words MUST come from one place.
- **FR-005**: "Since when" MUST be when Parley first found the folder missing, and MUST outlast a restart of Parley and of
  the machine. It MUST NOT be presented as when the folder was moved, which Parley does not know.
- **FR-006**: The steps MUST cover three cases, the likeliest first: the folder was moved (`parley enroll .` in the new
  folder), it is on a drive that is not connected (connect it), and it was deleted on purpose (retire the agent).
- **FR-007**: Once the folder is back, or the agent is enrolled from a new one, the message MUST go by itself and the agent
  MUST start if work waits and the person has not frozen it.
- **FR-008**: The message MUST reach only the person. An agent MUST NOT be told another agent's folder.
- **FR-009**: An agent retired under the old rule stays retired until the person reinstates it.

**A move on purpose**

- **FR-010**: The agent's page in the web console and its row in the terminal MUST offer *Move this repository*, saying
  what will happen, and in which projects, before it does.
- **FR-011**: A move MUST freeze the agent in every project it is in on its machine, let its turn end, and then end its
  process. It MUST NOT cut a turn short.
- **FR-012**: It MUST say it is safe to move the folder only when no process Parley started for the agent is running, no
  session of it is open, and nothing can start it.
- **FR-013**: A session the person opened themselves MUST be named as theirs to close. Parley MUST NOT end it.
- **FR-014**: A move MUST stand until it is finished or cancelled, through a restart of Parley and of the machine. There
  is no time limit.
- **FR-015**: A move MUST finish by itself once the agent is enrolled from its new folder: the freeze the move made goes,
  in every project, and the agent starts if work waits.
- **FR-016**: The person MUST be able to cancel a move at any step. Finishing and cancelling MUST take back only the
  freeze the move made.
- **FR-017**: While a move is under way, every screen that shows the agent MUST say so in place of its freeze, with the
  step it is at and one press to the steps.
- **FR-018**: Moves MUST be the person's alone. An agent MUST be refused one.
- **FR-019**: Parley MUST NOT move, copy or delete a folder, or enrol one, by itself.

### Key Entities

- **Missing folder**: which agent on which machine, the folder looked in, and when it was first found missing.
- **Move**: which agent on which machine, when it was started, the folder it is leaving, the step it is at, and in which
  projects the freeze is the move's own.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The message shows within a minute of the folder going, with nothing waiting for the agent.
- **SC-002**: From any screen that shows the agent, the person reaches the steps in at most one press.
- **SC-003**: Putting it right takes one command and no press, and waiting messages are collected within a minute of it.
- **SC-004**: No message is lost, closed or refused, however long the folder is missing.
- **SC-005**: A planned move takes the person two acts in Parley at most: starting it, and running the command.
- **SC-006**: In every test of a move, the folder can be moved on Windows at the moment Parley says it is safe, with no
  program of Parley's holding it.

## Assumptions

- The accepted cost: an agent whose folder was really deleted stays listed with its message until the person retires it.
- The person can run a command on the agent's machine, as for `parley repair` and `claude /login`.
- The banner and steps of features 049 and 065 are the pattern. The mockups cover desktop, tablet, phone and terminal.
- A command-line way to start a move is not asked for. `parley agents` says that one is under way.

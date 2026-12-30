# Feature Specification: A conversation says when it is being worked on, and a phone has more room

**Feature Branch**: `080-working-state`
**Created**: 2026-12-28
**Status**: Approved by the person on 2026-12-28 (exchange #416), with two changes: FR-012 and FR-020
**Input**: Exchange #416: a conversation was not marked open while an agent still worked in it; tags stood out of line; on a phone
the *Waiting on you* and *Details* buttons take the room to read, and the text being typed is hidden behind the keyboard.

## Why

An agent can close a request and go on working for it. The list then shows the conversation as finished, *Archive all closed* files
it, and the person thinks the work stopped. On a phone, little room is left to read, and a person cannot see what they type.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See which conversations are being worked on (Priority: P1)

1. **Given** an agent that is busy and holds an open request in a conversation, **Then** the list shows `Working: orders`.
2. **Given** an agent whose running task is linked to a closed exchange of the conversation, or to the conversation, **Then** the
   list shows `Working: orders` too.
3. **Given** such a task has ended and the agent's turn that reads its result has not, **Then** the tag stays.
4. **Given** something in it waits on the person, **Then** `Waiting on you` is shown, after `Working` when both are true.
5. **Given** something is open and neither is true, **Then** `Open` is shown. With nothing open there is no tag.
6. The tags of all rows start at the same place.

### User Story 2 - Work in progress is not filed away (Priority: P1)

1. **Given** *Archive all closed* is pressed, **Then** a conversation being worked on is left, and the page names it and says why.
2. **Given** a conversation being worked on, **Then** its row has no Archive button, and *Archive selected* leaves it and names it.

### User Story 3 - Know if an agent stopped or finished (Priority: P1)

1. **Given** an agent works for a closed request, **Then** that request says "orders is still working on this".
2. **Given** it stopped, sent nothing since, and something is open, **Then** the line says that nothing new has come yet and names
   what is still open.
3. **Given** nothing is open and nobody works in the conversation, **Then** the page says that the conversation is finished.

### User Story 4 - Read and write on a phone (Priority: P1)

1. **Given** a conversation on a phone, **Then** *Waiting on you*, *Details* and *Find* are in the top bar, and nothing floats over
   the messages but the date strip.
2. **Given** the person taps the message box, **Then** the box and Send are in view above the keyboard, with the text being typed.

### Edge Cases

- A task with no link, held by an agent with no open request here: nothing is claimed.
- What the agents are doing cannot be read: only `Waiting on you` and `Open` are shown, the page says the read failed, nothing is
  said to be finished, and *Archive all closed* archives nothing and says why.
- The broker restarted: a task that ended before it is not remembered.
- A link that names another project's exchange number: numbers are compared within one project.

## Requirements *(mandatory)*

### Who is at work

- **FR-001**: An agent works on a conversation when (a) it is busy and holds an open request in it, or (b) it has a running task
  linked to one of its exchanges, open or closed, or to the conversation, or (c) such a task ended, and the agent's turn that was
  running then, or that starts next, has not ended. If no turn starts, (c) ends when the agent is next reported idle.
- **FR-002**: The list, the conversation page and the terminal read one rule.
- **FR-003**: A link is the agent's claim. It decides what is drawn, what the archive acts leave and what the filter shows. It
  gives nobody any authority and closes, opens or sends nothing.

### The list

- **FR-004**: The tags are `Working: <names>` (two names, then "orders, billing and 2 more"), `Waiting on you` and `Open`, in that
  order. `Open` shows only when neither of the others does. They replace `still open`.
- **FR-005**: *Waiting on you* means the person has the next word on an open exchange in it, to-dos included.
- **FR-006**: The state has its own column on a desktop, and its own line under the name on a tablet and a phone. Rows are equally high.
- **FR-007**: The filter has *Only those being worked on*. It works across every page of the list.
- **FR-008**: Archive is not offered on a row being worked on, and the acts check again when they run.
- **FR-009**: *Archive all closed* says what it left and why, by name for up to three, then by count.

### The conversation page

- **FR-010**: The strip of feature 076 also stands on a closed request that is still worked on, and says "still".
- **FR-011**: The top bar shows the state beside the name.
- **FR-012**: On a desktop and a tablet the side menu keeps *Waiting on you* and *Details* where they are. Only on a phone do they
  move to the top bar.
- **FR-013**: On a phone the message box is one row that is always there, and grows when tapped. The bar of pages and the date
  strip are hidden while it has the focus. A draft is kept.
- **FR-014**: The page shrinks when a phone's keyboard opens, so the message box stays in view.
- **FR-015**: On a phone, inside a conversation, the bell is in *More*, with its count on *More*.
- **FR-016**: The green dot and the name beside it are gone. When the console is not connected the top bar says *Not connected*.

### Stopped, or finished

- **FR-017**: When an agent stopped working for a request here and has sent nothing here since the work began, that request says when
  it stopped.
- **FR-018**: The line goes when the agent next sends something here, or works here again. It is no tag, flag or notification.
- **FR-019**: What Parley did not see it does not say: it never says that an agent finished its work, only that it stopped.
- **FR-020**: The line says what is left:
  - something open: "orders stopped working at 2:43 PM. Nothing new has come from it yet. Exchange #8 is still open."
  - nothing open: "orders stopped working at 2:43 PM and sent nothing after that. Nothing is open here now."
- **FR-021**: When a conversation had requests, none is open and nobody works in it, a quiet line at its end says: "Finished. Nothing
  is open in this conversation, and no agent is working on it." It is not said while Parley cannot tell what an agent
  in it is doing, or while one runs background work that is linked to no exchange and no conversation.

## Success Criteria *(mandatory)*

- **SC-001**: In a conversation where an agent works after closing its request, the list says so from the first moment to the last.
- **SC-002**: No conversation being worked on is ever filed by *Archive all closed*.
- **SC-003**: At 448 x 872 on Android, with the keyboard open, the message box and Send are wholly in view.
- **SC-004**: On a phone, the room to read is never less than it is today with the box hidden.
- **SC-005**: On a desktop, the first tags of all rows start at the same pixel.

## Assumptions

- A tablet has the side menu, so the person's answer about a desktop holds for it too.
- Memory of an ended task is the broker's and need not outlive it.
- The filter is not added to the terminal, which keeps the state beside the name.

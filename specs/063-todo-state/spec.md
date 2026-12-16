# Feature Specification: To-do state on the to-do entry, and Close

**Feature Branch**: `063-todo-state`
**Created**: 2026-12-16
**Status**: Draft
**Input**: Owner request in Parley exchange #251 (conversation `mark-as-done`), with the owner's answers of 2026-12-16:
"When I mark an item as done, it shouldn't generate a new conversation entry - it should just mark that entry as done. We
also need a 'won't do' or 'closed without action' type outcome on the conversation entry - same behavior, just different
outcome." Answers: (1) the state is metadata, not a conversation piece; the done can come days later and far down the
conversation, so show the time on the original entry, the one that had the Mark done button. (2) The existing close is
fine; there is no button for it. (3) To-dos only.

## Background

A to-do is a step an agent hands the person in a Result's `todos` (SPEC.md §5.3). Each opens as its own Request from the
agent to the person. Today the person ends one in two ways:

- **Mark done** sends the person's own Result, outcome `done`, words `Done.`. The conversation views show that Result as a
  new entry at the bottom of the conversation, which may be days and many entries after the to-do it ends.
- **Close without an answer** (`close_request`, SPEC.md §10.2) ends it `closed`. It exists in the protocol, but no surface
  offers it on a to-do: the console offers it only on the person's own Requests, in Held-up work.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Marking a to-do done changes the to-do, and adds nothing (Priority: P1)

The person reads a conversation where an agent handed them "Merge https://example.com/billing/pull/152". They merge it
and press Mark done. The to-do entry now reads as done, with when, for example "Done · 16 Dec 14:40". No new entry
appears at the bottom of the conversation. The agent is told exactly as today.

**Why this priority**: It is the owner's main complaint. A done three days later lands far from what it ends, and the
person has to scroll to learn that a to-do is finished.

**Independent Test**: Mark a to-do done in the web console and in the terminal. The conversation has the same number of
entries as before, the to-do entry shows Done and the time, and the agent's next inbox collection carries the Result.

**Acceptance Scenarios**:

1. **Given** an open to-do in a conversation, **When** the person marks it done, **Then** the to-do entry shows "Done"
   and the local date and time it was marked, and no new entry is added to the conversation.
2. **Given** a to-do marked done, **When** the agent collects its inbox, **Then** it receives the person's `done` Result
   with the to-do attached, as today.
3. **Given** a to-do marked done, **When** anyone opens the conversation later, on any surface that shows it, **Then**
   the to-do entry shows its state and time, and the Mark done button is gone.
4. **Given** a to-do marked done in a conversation where the person owed nothing else, **When** a close poll was waiting
   on them, **Then** it counts as their yes, as today (SPEC.md §5.0).

---

### User Story 2 - Closing a to-do without action (Priority: P2)

An agent hands the person a step they decide not to take, for example "Approve the staging deployment" after the plan
changed. Beside Mark done there is a second button, Close. One press ends the to-do with the existing `closed`
outcome. The to-do entry shows "Closed · 16 Dec 14:42". No new entry is added. The agent is told as for any close.

**Why this priority**: Today the person cannot end a to-do they will not do, so it waits on them forever, or they answer
it in words.

**Independent Test**: Press Close on a to-do in the web console, in its Inbox and in the terminal. The exchange ends
`closed`, the entry shows Closed and the time, no new entry is added, and the agent receives the broker's `closed`
Result.

**Acceptance Scenarios**:

1. **Given** an open to-do, **When** the person presses Close, **Then** the to-do ends `closed` without words, and the
   conversation stays open.
2. **Given** a to-do closed with Close, **When** the conversation is shown, **Then** the to-do entry shows "Closed"
   and the time, and neither the broker's `closed` Result nor anything else is added as an entry.
3. **Given** Close and Mark done side by side, **When** the person reads them before pressing, **Then** each says
   plainly what it sends and that the agent is told.

---

### User Story 3 - Everything else stays as it is (Priority: P3)

The fold applies to a to-do's one-press endings only. An ordinary question an agent asks the person, the person's answer
in words, and every exchange between agents look exactly as today.

**Independent Test**: In one conversation with a to-do, an ordinary question to the person and an agent-to-agent
exchange, end each. Only the to-do's ending is folded.

**Acceptance Scenarios**:

1. **Given** an ordinary Request to the person, **When** the person answers it, **Then** the answer is its own entry as
   today.
2. **Given** a to-do the person answers in words instead of with a button, **When** the conversation is shown, **Then**
   the words are their own entry, as any answer, and the to-do entry also shows its state and time.

---

### Edge Cases

- **The conversation is closed while a to-do is open.** The broker ends the to-do `closed`. The to-do entry shows
  "Closed with the conversation" and the time, folded like Close.
- **The agent settles the to-do as its own question** (SPEC.md §5.6). The agent's message stays an entry, since it is
  something said. The to-do entry shows "Settled" and the time.
- **The to-do was moved to another conversation** (SPEC.md §5.0). Its state shows where the to-do now is.
- **Retention has pruned the message text** (SPEC.md §9.4). The state still shows, from the exchange's rolled-up outcome
  and the time it closed. If the to-do's own text was pruned, what is left is drawn as today, nothing of it folded, and
  the state shows on the first of it.
- **The person gave a reason for closing** (the terminal's Close a request without answering, or closing a whole
  conversation). The broker's notice carries their words, so it is drawn as an entry, as any answer in words is.
- **Two surfaces end the same to-do at once.** The first wins, as today; the second is told it was already ended, and its
  view then shows the state the first applied.
- **The person presses Close on their last open item in a conversation with a close poll waiting on them.** See FR-009.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Every surface that shows a conversation's entries (web console conversation page, terminal transcript)
  MUST show, on the to-do entry itself, how a to-do ended: Done, Closed, Closed with the conversation, or Settled (or
  how the person's worded answer came out), with the local date and time it ended. While it waits, the web page shows
  "Waiting on you" with its buttons; the terminal shows the to-do line, and its keys.
- **FR-002**: Those surfaces MUST NOT show as a separate entry the person's Result sent by Mark done, or the broker's
  `closed` Result that ends a to-do, whether from Close or from closing the conversation.
- **FR-003**: A Result on a to-do that carries the person's own words (anything other than Mark done's fixed words)
  MUST still show as its own entry.
- **FR-004**: The time shown MUST be when the to-do ended, not when it was opened, and MUST follow the surface's existing
  local-time display.
- **FR-005**: Wherever Mark done is offered (conversation page, Inbox, terminal), Close MUST be offered beside it,
  for the same to-dos and under the same conditions.
- **FR-006**: Close MUST end the to-do with the existing close-without-an-answer operation and no reason text, so the
  exchange ends `closed`, the conversation stays open, and the agent receives the broker's `closed` Result as today.
- **FR-007**: Close MUST take one press, like Mark done, and MUST say before it is pressed what it does and that the
  agent is told.
- **FR-008**: Nothing sent, stored or delivered may change: the agent receives the same messages as today, and reading an
  exchange as a record (`read_exchange`, exports) still shows every message.
- **FR-009**: Close on the last thing the person owes or is owed in a conversation MUST count as their yes to a close
  poll waiting on them, exactly as Mark done does (SPEC.md §5.0). This holds for the person's close of a to-do only, not
  for their close of any other Request, and in the same write as the close.
- **FR-010**: SPEC.md MUST be updated in the same change: §5.3 (how a to-do's ending is shown, and that Close is a
  surface for `close_request`), §5.0 (FR-009) and §17 question 18.

### Key Entities

- **To-do**: a Request from an agent to the person, opened by the broker from a Result's `todos`. Its state comes from
  its exchange: open, or closed with an outcome (`done`, `closed`, `settled`, or a worded answer) and the time it closed.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Marking a to-do done or Close adds 0 entries to the conversation on every surface.
- **SC-002**: The person can tell whether any to-do is finished, and when, from the to-do entry alone, without
  scrolling, in 100% of cases including after retention.
- **SC-003**: The agent receives the same messages for a to-do as before this feature, checked by comparing its inbox
  for Mark done before and after.
- **SC-004**: The person can end a to-do they will not do in one press from every place Mark done is offered.

## Assumptions

- This is a change to how surfaces show things, plus one new button. No new outcome, no wire change, no store migration
  (owner answer 2 rules out a new outcome).
- Labels (owner, exchange #251): the button is "Close", not "Won't do"; the ended states are "Done", "Closed", "Closed
  with the conversation" and "Settled". The terminal key is `t`, since c, w, o, n and d are taken there (owner did not
  object). Mockups approved 2026-12-16 with that one change.
- The fold applies to the conversation views. The Inbox's views of what waits on the person already drop a to-do once
  it ends.
- Agents' records (`read_exchange`, search, export) stay whole, because they are records, not views.
- Install note: this ships in `src`. FR-009 changes a broker rule (§5.0) but nothing on the wire, so the protocol stays
  0.26 and `VersionPrefix` takes a patch bump.

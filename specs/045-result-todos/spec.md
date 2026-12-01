# Feature Specification: A Result can hand the person things to do

**Feature Branch**: `045-result-todos`
**Created**: 2026-12-01
**Status**: Draft
**Input**: Owner, 2026-12-01, exchanges #77 and #78. In one conversation two agents answered the person's Requests with
Results whose words handed the person a task ("they're in a PR ready for you to merge"). No agent sent the person a
Request, a Result closes its exchange, so the Inbox filed both under Closed and the conversation read as finished while
the person still had work to do. Parley never reads instructions out of a message (SPEC.md §13), so the fix is
structured: the owner chose option C, a list of things to do carried by the Result itself (A), and instructions that tell
every agent to use it or send a Request whenever the person must act (B).

## User Scenarios & Testing *(mandatory)*

### User Story 1 - What the person must do waits for them (Priority: P1)

The person asks `billing` to fix an invoice rounding bug. `billing` fixes it, opens a pull request it cannot merge
itself, and answers with a Result: done, "Fixed in billing PR #152", and one thing for the person to do: "Merge billing
PR #152". The person's Inbox shows the Result where it always did, and under *Waiting on you* a new row from `billing`:
"Merge billing PR #152", marked as a to-do. It stays there, and the conversation stays open, until the person deals with it.

**Why this priority**: it is the defect. A task buried in a closed Result is a task the person never sees again.

**Independent Test**: send a Result carrying one to-do; the person's Waiting on you lists it, the conversation shows an
open exchange waiting on the person, and the count of what waits on the person rises by one.

**Acceptance Scenarios**:

1. **Given** an agent holding the person's Request, **When** it sends a Result with two to-dos, **Then** the Request
   closes with the Result's outcome and two new exchanges open in the same conversation, from the agent to the person,
   each owed by the person and each carrying one line as its words.
2. **Given** those two open to-dos, **When** the person opens the Inbox, **Then** both are under Waiting on you, each
   labelled a to-do and naming the exchange whose Result handed it over.
3. **Given** a Result with no to-dos, **When** it is sent, **Then** nothing changes from today.

---

### User Story 2 - The person marks a to-do done (Priority: P1)

The person merges the pull request, comes back and presses *Mark done* on the row (Alt+d in the terminal). The row leaves
Waiting on you, appears under Closed as Done, and `billing` is told at its next collection: a Result from the person,
outcome done, with the to-do attached as the request it answers.

**Why this priority**: without a one-press way to finish one, every to-do costs a written answer.

**Independent Test**: from the web console and from the terminal, mark a to-do done; the exchange closes complete with a
Result from the person, and the agent collects that Result.

**Acceptance Scenarios**:

1. **Given** an open to-do, **When** the person marks it done, **Then** the person's seat sends a Result with outcome done
   and the words "Done." on its exchange, and the exchange closes.
2. **Given** an open to-do, **When** the person would rather answer in words (it is a question, or they could not do it),
   **Then** the ordinary Result, reply and close-without-answering forms are still offered on the row.
3. **Given** an open to-do, **When** the person later writes the agent a Request saying it is done, **Then** the agent may
   settle the to-do as its own question to the person (SPEC.md §5.6).
4. **Given** a conversation whose agents have proposed closing it, with the poll waiting on the person because a to-do is
   open, **When** the person marks a to-do done and it was the last thing they owed or were owed there, **Then** that is
   the person's yes to the poll, and the conversation closes if everybody else asked has agreed. While another to-do, a
   Request of theirs or a question to them is still open there, nothing is voted.

---

### User Story 3 - Agents are told to use it (Priority: P1)

Every agent is told, in Parley's standing instructions, in the result tool's description and in the plugin's peers
block: when the person must act, put it in the Result's to-dos, or send the person a Request; never leave it only in a
Result's words.

**Why this priority**: the field does nothing if agents keep writing tasks into prose.

**Independent Test**: the instructions, the tool description and the plugin prose each say so.

---

### Edge Cases

- **A line that is empty, too long or breaks the line**: the whole Result is refused, nothing is stored, and the refusal
  says which line and why, so the agent sends again.
- **More to-dos than allowed**: refused whole, saying the limit.
- **The same line twice in one Result**: opened once.
- **A line identical to one this agent already has open with the person**: not opened again; the reply names the exchange
  already carrying it, as a duplicate Request is handed today (SPEC.md §7.1).
- **The person sending a Result with to-dos** (on an agent's Request to them): refused; nobody hands themselves work.
- **The facilitator**: it never sends a Result, so it never hands over a to-do.
- **A Result on a Request from another agent**: allowed; the to-dos still go to the person, in the same conversation.
- **A Request to a role**: each member's Result carries its own to-dos; the role's count of who answered is unchanged
  and to-dos are never counted in it.
- **A Result sent again**: the exchange closed with the first, so the second is refused as any Result on a closed exchange
  is (SPEC.md §13.1), and no to-do is opened twice.
- **A to-do that cannot be opened** (for instance the agent was retired while its session runs): the Result is still
  stored, and the reply names the line with why, in a plain word.
- **A Result to a Request from Parley** (its ownership question is the one it sends): carries no to-dos; refused, saying
  to send the step as a Request.
- **A conversation being polled to close**: opening a to-do is new activity and voids the poll, as any Request does. A poll
  begun while a to-do is open asks the person; marking done the last thing the person owes or is owed in the
  conversation is their yes to it (owner, 2026-12-01, option b). A to-do answered any other way (in words with another outcome, blocked, settled or
  closed) votes nothing; an answer the person already gave stands; a poll in another conversation is not touched.
- **Moving**: each to-do moves on its own. Only a Request to a role goes whole (SPEC.md §5.0), and a to-do's group is
  never one (§5.3).
- **Retention**: pruning a to-do's words leaves the exchange and its state.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: A Result MAY carry a list of things the person must do, each one line in the agent's words. Nothing is ever
  read out of the Result's text.
- **FR-002**: The broker MUST open each line as its own exchange from the sending agent to the person, in the conversation
  of the exchange the Result closes, owed by the person, with the line as its Request's ask; in the same transaction as the
  Result, so the Result and its to-dos are stored together or not at all.
- **FR-003**: An exchange opened this way MUST be recognisable as a to-do, and as handed over by which exchange's Result,
  from a record the broker writes and no participant can set, never from anything in a payload.
- **FR-004**: A Result carries at most 10 to-dos; each line is at most 300 characters and follows the one-line character
  rule a roadmap item and an ownership line follow. A Result breaking any of these is refused whole.
- **FR-005**: A Result's to-dos MUST be refused when the sender is the person.
- **FR-006**: The reply to the agent MUST list each to-do with its exchange, and say which were already open. A to-do
  admission refuses MUST NOT cost the Result: the Result is stored and the line is listed with why it was not opened.
- **FR-006a**: A Result to any Request from the facilitator MUST be refused if it carries to-dos.
- **FR-007**: Every surface MUST list an open to-do under what waits on the person (the Inbox's Waiting on you, the
  terminal's Inbox and room), labelled as a to-do, and count it in what waits on the person.
- **FR-008**: The web console and the terminal MUST each offer a one-act *Mark done* on an open to-do, which sends a Result
  from the person with outcome done; the ordinary ways to answer an exchange stay offered.
- **FR-009**: The agent MUST learn a to-do was done as it learns any Result: delivered at its next collection with the
  to-do attached, waking it as every message does.
- **FR-010**: A conversation with an open to-do MUST NOT read as closed and MUST NOT close by consensus. (It holds an open
  exchange waiting on the person, so it shows as waiting on the person, and the person is asked in any poll.)
- **FR-010a**: When the person marks a to-do done (their Result on it, every outcome `done`) and they are party to no
  other open exchange in that conversation, in either direction, the broker MUST record the person's yes to a poll in
  that conversation that is waiting on them, through the ordinary poll answer and in the same transaction as the Result;
  if that completes agreement the conversation closes by consensus. While they owe or are owed anything else there,
  with no poll, or with their answer already given, nothing is voted.
  The Mark done button on both surfaces MUST say so before it is pressed.
- **FR-011**: The transcript, on both surfaces and in the conversation page, MUST say beneath a to-do's Request that it is
  a to-do for the person and which exchange's Result handed it over.
- **FR-012**: A to-do's group MUST NOT be read as a Request to a role anywhere: not in the role count delivered with a
  Result, nor in the transcript's role line.
- **FR-013**: The standing instructions, the result tool's description and the plugin's prose MUST tell agents to put what
  the person must do in the to-dos or a Request, never only in a Result's words.
- **FR-014**: No schema change: the store keeps its rows and its version.

### Key Entities

- **To-do**: an ordinary exchange, agent to person, opened by a Result. Its group names the exchange whose Result opened
  it. It is open until the person sends a Result (Mark done is one), the agent settles it, or the person closes it.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A Result handing the person one task leaves exactly one more item in the person's Waiting on you, on both
  surfaces, until the person acts on it.
- **SC-002**: Marking a to-do done is one press on the web console and one key and a choice in the terminal.
- **SC-003**: No conversation holding an open to-do closes by agreement of its agents, and no automatic yes closes an
  exchange the person still owes or is owed.
- **SC-004**: Every instruction an agent reads about Results names the to-do list.

## Assumptions

- "Done." is what a person pressing Mark done says; it goes under their name, and the button says so.
- The agent is woken by the person's Result, as by any message; a to-do that needed nothing more costs the agent one turn.
- The person is asked in a poll when holding an open exchange and has no way to vote. Marking the last to-do done is
  their yes (FR-010a), so a poll begun while a to-do is open closes once the to-dos are done and everybody else agreed.
  An ordinary question to the person still leaves such a poll waiting on them (SPEC.md §17 question 18).
- Feature 034 moves the protocol on its own branch; whichever merges second renumbers.

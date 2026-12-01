# Feature Specification: Graph actions and stalled work

**Feature Branch**: `044-graph-actions`
**Created**: 2026-12-01
**Status**: Draft
**Input**: The owner's approval in exchange #71 (2026-12-01): a menu on each node of the web console's graph, and the
graph drawing an agent that owes work nobody is doing.

## Background

The graph (feature 041, reworked by 042 and 043) is the panel every console page can open. It draws Parley at the top,
each agent at work, what each holds, what waits for it and its background tasks. Two things are missing:

- **Nothing in it can be acted on** except a few links on names. To do anything about what the graph shows, the person
  has to go and find the agent's page or the conversation.
- **A stall leaves it empty.** It draws only agents in a turn or with background work. An agent that owes work and is
  not doing it is left out and counted as hidden, so the one thing the person most needs to see is the thing not shown.
  The owner saw exactly that.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See a stall at once (Priority: P1)

The person opens the graph. An agent owes three exchanges, but it is not running, or it is frozen, or it is running and
idle. Today the graph says "Nothing is being worked on right now." With this feature the agent is drawn first, marked
plainly as owing work that is not being worked on, with how many it owes and each exchange it owes under it.

**Why this priority**: a stall is the case the person asked about, and today it is invisible.

**Independent Test**: a deployment with one agent not running that owes two exchanges. The graph draws it, says it owes
2 and is not being worked on, and draws both exchanges under it.

**Acceptance Scenarios**:

1. **Given** an agent not running that owes 2 exchanges, **When** the graph is drawn, **Then** it is drawn before every
   working agent, marked as stalled, with the words "owes 2, not being worked on", and the two exchanges under it.
2. **Given** an agent that owes nothing and is not at work, **When** the graph is drawn, **Then** it is not drawn and is
   counted as hidden, as today.
3. **Given** an agent open outside Parley that owes work, **When** the graph is drawn, **Then** it is drawn with the work
   it owes, and the words say Parley cannot tell whether it is working on it; it is never called stopped (SPEC.md §11.6).
4. **Given** an agent that owes work and is itself waiting on an answer from another participant, **When** the graph is
   drawn, **Then** it is drawn with the work it owes and says whom it is waiting on, without the stall's alarm: waiting is
   not stopped.
5. **Given** a stalled agent, **When** the list after the picture is read, **Then** it says the same: owes N, not being
   worked on, and each exchange.

---

### User Story 2 - Act on an agent from the graph (Priority: P1)

The person selects an agent in the graph by clicking it, tapping it, or tabbing to it and pressing Enter or Space. A menu
opens beside it: open its page; send it a Request; stop or restart it once its turn is over; freeze or unfreeze it; what
it is responsible for; its conversations. Each entry goes to a page or form the console already has, and anything that
changes the deployment still asks there first.

**Why this priority**: the graph shows a problem; the person's next step is to act on it.

**Independent Test**: open the menu on an agent and follow each entry to its existing page.

**Acceptance Scenarios**:

1. **Given** a running agent Parley started, not frozen, **When** its menu opens, **Then** it offers Open its page, Send
   it a Request, Stop after its turn, Restart after its turn, Freeze, What it is responsible for and Its conversations.
2. **Given** a frozen agent, **When** its menu opens, **Then** it offers Unfreeze and offers neither Stop nor Restart (a
   frozen agent is already stopped once its turn ends, and the broker refuses a restart), as the agent's page does.
3. **Given** an agent open outside Parley, not running, or left running by a node that is gone, **When** its menu opens,
   **Then** it offers neither Stop nor Restart. Retire, purge and kill are never in the menu.
4. **Given** the person chooses Send it a Request, **When** they name the conversation and press Start, **Then** the
   conversation page opens with that agent ticked as the recipient and nothing sent.
5. **Given** an agent serving two projects, **When** its menu opens, **Then** Freeze or Unfreeze is offered for each
   project, as the graph's list offers today.

---

### User Story 3 - Act on a piece of work (Priority: P2)

The person selects a held or queued exchange. The menu offers: open the conversation at that exchange; move it to another
conversation; spin off a new conversation from it.

**Acceptance Scenarios**:

1. **Given** a queued exchange, **When** its menu opens, **Then** Open at this exchange goes to the conversation scrolled
   to the exchange's Request, Move goes to the move page with that exchange picked, and Spin off goes to the spin-off
   page starting from that Request.
2. **Given** an exchange whose Request could not be read, **When** its menu opens, **Then** Open still goes to the
   conversation, and Spin off starts from the conversation as a whole.

---

### User Story 4 - Act on a background task and on Parley (Priority: P3)

A background task's menu offers the link the agent gave for it, when there is one, and the agent's page. Parley's own box
offers the Inbox and each project's Health.

---

### User Story 5 - Use it on a phone, a tablet and with the keyboard (Priority: P1)

On a desktop or tablet the menu opens beside the node it belongs to and stays inside the panel. On a phone it opens as a
sheet from the bottom of the screen, its entries large enough to tap. With the keyboard, Enter or Space on a node opens
the menu with the focus on its first entry; the arrow keys move between entries; Escape closes it and returns the focus to
the node. A screen reader is told each node's name and that it opens a menu, and the menu is named for its node.

**Acceptance Scenarios**:

1. **Given** a phone-sized window, **When** a node is tapped, **Then** a bottom sheet opens with the node's name as its
   heading, a Close button, and its entries.
2. **Given** a menu is open, **When** the graph refreshes, **Then** the menu stays open and is not swapped out under the
   person; the picture is brought up to date after it closes.
3. **Given** a menu is open, **When** the person clicks or taps outside it, presses Escape or moves the focus out of it,
   **Then** it closes.
4. **Given** the person drags the picture, **When** they let go, **Then** no menu opens: a drag is not a click.

### Edge Cases

- An agent at work in one project and owing work in another is drawn once, as at work, with all its work, as today.
- A stalled agent owing more exchanges than the graph reads is counted in full from the wait-for graph; the exchanges
  drawn are bounded as they are today, and what was left out is said.
- The person seat, the facilitator and retired agents are never drawn, stalled or not.
- An agent filtered out by the person's filter is not drawn, stalled or not.
- The menu holds only links and one GET form; its words that come from an agent (a conversation's name, an agent's name)
  are drawn as text, never as markup.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The graph MUST draw every agent that owes at least one open exchange and is not at work, as well as every
  agent at work. An agent owes an exchange when the wait-for graph says the exchange waits on it.
- **FR-002**: A stalled agent MUST be drawn before the agents at work, in a style that cannot be mistaken for work under
  way, with words that say how many exchanges it owes and why nothing is doing them, in the console's existing marks: a
  frozen agent, an agent not running, an idle one, one left running by a gone node, one open outside Parley, and one
  waiting on somebody else each have their own words. No words may claim an agent whose turns nobody reports is stopped.
- **FR-003**: The root's line MUST count stalled agents beside working ones.
- **FR-004**: The exchanges a stalled agent owes MUST be drawn under it as held (collected) or queued (not collected), as
  for an agent at work, but a stalled agent with nothing collected draws no "nothing it holds" box.
- **FR-005**: Every node in the picture (Parley, an agent, a held or queued exchange, a background task) MUST open a menu
  when clicked, tapped, or focused and Enter or Space is pressed. Folding an agent stays its own button.
- **FR-006**: The menu's entries MUST each be a link to a page the console already has, or the existing GET form that
  names a new conversation; no entry posts, and every act that changes the deployment keeps the confirmation its page
  already asks for.
- **FR-007**: An agent's menu MUST offer exactly: Open its page; Send it a Request; Stop after its turn and Restart after its
  turn (only where its page offers them); Freeze or Unfreeze for each project it serves; What it is responsible for; Its
  conversations.
- **FR-008**: A held or queued exchange's menu MUST offer: Open at this exchange; Move to another conversation; Spin off a
  new conversation from it.
- **FR-009**: A background task's menu MUST offer its link where the agent gave one, then the agent's page.
- **FR-010**: Parley's menu MUST offer the Inbox and the Health page of each project the console serves.
- **FR-011**: On a viewport as narrow as a phone the menu MUST open as a bottom sheet; elsewhere beside its node, inside
  the panel.
- **FR-012**: The menu MUST be reachable and usable by keyboard alone, return the focus to its node when closed, and be
  named for its node to a screen reader.
- **FR-013**: While a menu is open the panel's refresh MUST NOT replace it.
- **FR-014**: The list after the picture MUST carry every fact the picture adds (the stall and its words) and the same
  entries as links, so nothing depends on the picture.
- **FR-015**: Reading the graph MUST still change nothing: what a stalled agent owes is read from the record as it is for
  an agent at work.

### Key Entities

- **Stalled agent**: an agent drawn on the graph because it owes open exchanges and no turn or background work runs for it.
  It has a count of what it owes, a reason (frozen, not running, idle, left running, open outside, waiting on somebody),
  and the exchanges read for it.
- **Node menu**: the entries for one node, each a label and where it goes.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: An agent that owes work and is not doing it is shown on the graph in every case; the graph never says
  "nothing is being worked on" without also drawing what is owed.
- **SC-002**: From the graph, the person reaches the page for any of the listed acts in two selections (the node, then the
  entry).
- **SC-003**: Every menu entry can be reached and followed with the keyboard alone, and on a phone every entry is at least
  48 pixels tall.
- **SC-004**: No new way exists to change the deployment without the confirmation the console asked for before.

## Assumptions

- The graph is the panel's fragment, `/Graph`; it has no page of its own with the console's frame, so "the graph's full
  page" is the panel, which fills the window on a phone. The menu lives in the fragment, so it is wherever the graph is.
- **Reply is not offered on a piece of work.** Each open exchange has one edge in the wait-for graph, on whoever holds the
  next word (SPEC.md §7.2). The graph draws exchanges whose next word is the agent's, so the next word is never the
  person's on a drawn exchange. Open at this exchange reaches the conversation, where Reply to this sits on any question
  that does wait on the person. Recorded as an open question for the owner.
- **Start is not offered on a stalled agent.** The approved list names Stop and Restart only. The agent's page, the first
  entry, offers Start behind its confirmation. Recorded as an open question for the owner.
- A stalled agent's menu is the same as any agent's, as the owner asked.

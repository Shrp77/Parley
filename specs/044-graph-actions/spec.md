# Feature Specification: Graph actions and stalled work

**Feature Branch**: `044-graph-actions`
**Created**: 2026-12-01
**Status**: Draft
**Input**: The owner's approval in exchange #71 (2026-12-01): a menu on each node of the web console's graph, and the
graph drawing an agent that owes work nobody is doing. The owner's decisions later the same day, in exchange #71: Reply
stays off the graph; Start on a stalled agent's menu; and a view on All Agents of every agent holding up work, with what
that work is and a way to act on it, since "it's possible some of the work has been OBE (Overcome By Events)". The owner's
three answers about that view, also in exchange #71 the same day: Close without answering on the person's own held-up
Request; a switch, off by default, that also lists the calm cases; and a "N held up" link on the By state view.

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
6. **Given** a stalled agent that is not running, whose machine's node can start it, and that is neither frozen nor open
   outside Parley, **When** its menu opens, **Then** it offers Start it, which goes to the console's existing Start page and
   its confirmation; nothing starts from the menu. **Given** any other agent (at work, frozen, stranded, open outside
   Parley, or running), **Then** Start it is not offered.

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

### User Story 6 - See every agent holding up work, and judge each piece (Priority: P1)

The person opens All Agents and chooses **Held-up work**. Every agent the graph draws as stalled is listed, across every
project the console serves, grouped by agent, with why nothing is doing its work. Under each agent is each exchange it
owes: the project, the conversation, exchange #N, who asked, what was asked (neutralised, cut short), and how long it has
waited. Some of it may have been overtaken by events, so each line offers what the console already has: open it at the
exchange, move it, or close the conversation it is in; and the agent offers Start it (where its graph menu does) or
Unfreeze (where it is frozen). Each goes to its existing page, which describes the act and asks first.

**Why this priority**: the graph shows a stall; this is where the person goes through all of them and clears what is stale.

**Independent Test**: orders is not running and owes two exchanges, stock is frozen and owes one. The view lists both,
each exchange with its conversation, number, ask and wait, and each link goes to an existing page.

**Acceptance Scenarios**:

1. **Given** stalled agents in two projects, **When** Held-up work is opened, **Then** they are listed together, each line
   naming its project.
2. **Given** an agent at work that also owes exchanges, **When** the view is drawn, **Then** it is not listed: its work is
   being worked on. The rule is the graph's, one rule in Parley.Client.
3. **Given** a held-up exchange, **When** its line is read, **Then** it offers Open at this exchange, Move to another
   conversation and Close its conversation, each a link to the existing page, the last to the force-conclude page with its
   confirmation, and the view says that closing ends every open exchange in that conversation.
4. **Given** nothing is held up, **When** the view is opened, **Then** it says so in a sentence.
5. **Given** a project that cannot be read, **When** the view is drawn, **Then** the others are listed and the project is
   named.
6. **Given** a phone, a tablet or a desktop, **When** the view is drawn, **Then** each line's facts come first and its links
   wrap below them on a phone and sit beside them where there is room; every link is at least 48 pixels tall on a phone,
   reachable by keyboard, and named for its exchange to a screen reader.
7. **Given** a held-up exchange whose Request the person sent, **When** its line is read, **Then** it also offers Close
   without answering, which submits the Inbox's own Close form for that exchange (SPEC.md §10.2's `close_request`) and
   lands on the Inbox's Closed view saying what was done. A Request between two agents is never offered it.
8. **Given** the switch "Also list work that is waiting" is off, as it is until the person turns it on, **When** the view
   is drawn, **Then** only the alarmed stalls are listed. **Given** it is on, **Then** an agent waiting on somebody else,
   one open outside Parley, one left running by a node that is gone and one whose turns nobody reports are listed after
   them, under "Waiting, not stalled", edged in the outline colour and never called stalled or counted as held up. The
   browser remembers the switch, as it remembers the graph's choices.
9. **Given** the By state view and an agent holding up work, **When** it is drawn, **Then** a "N held up" link beside the
   view toggle opens Held-up work with the same project and search. **Given** nothing is held up, **Then** nothing is
   drawn there.

### Edge Cases

- An agent at work in one project and owing work in another is drawn once, as at work, with all its work, as today.
- A stalled agent owing more exchanges than the graph reads is counted in full from the wait-for graph; the exchanges
  drawn are bounded as they are today, and what was left out is said.
- The person seat, the facilitator and retired agents are never drawn, stalled or not.
- An agent filtered out by the person's filter is not drawn, stalled or not. Whether an agent is at work, stalled or
  calm is decided across every project first; the filter only chooses what is drawn. An agent at work in one project
  and owing work in a chosen one is drawn as at work, never as a stall, under either filter. Held-up work's project
  filter is the same: an agent is listed only when it owes work in that project, counted there.
- The menu holds only links and one GET form; its words that come from an agent (a conversation's name, an agent's name)
  are drawn as text, never as markup.
- **Closing one exchange that was overtaken by events.** The console has no page that closes a single exchange between two
  agents, and the broker has no such operation: SPEC.md §10.2's `close_request` closes only a Request the person is a
  party to. The view offers what exists: close the whole conversation (`force_conclude`), or move the exchange alone to a
  new conversation and close that one. On a Request the person sent, it also offers `close_request` itself, through the
  Inbox's existing Close form (the owner, exchange #71). No broker operation is added.
- The conversations list beside the pinned graph (1440 pixels wide) drew each name one letter a line, on main as well: its
  fixed columns needed more room than the panel leaves. It lays out by the list's own width now, as the data grids do.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The graph MUST draw every agent that owes at least one open exchange and is not at work, as well as every
  agent at work. An agent owes an exchange when the wait-for graph says the exchange waits on it.
- **FR-002**: An agent that owes open exchanges while no turn or background work runs for it MUST be drawn with words
  that say how many exchanges it owes and why, in the console's existing marks: a frozen agent, an agent not running, an
  idle one, a stranded one, one whose last turn ended on refused permissions, one left running by a gone node, one open
  outside Parley, one whose turns nobody reports, and one waiting on somebody else each have their own words. Where
  nothing will move the work on its own (frozen, not running, idle, stranded, refused permissions) it is a stall: drawn
  before the agents at work, in a style that cannot be mistaken for work under way, and counted as stalled. Where Parley
  cannot tell whether it is working (left running, open outside Parley, turns nobody reports), or it is waiting on
  somebody else with nothing sent to it left uncollected, it is calm: drawn after the agents at work, never in the
  stall's style and never counted as stalled. Calm wins over a freeze: a frozen agent open outside Parley or left running
  says it is frozen and is still calm. No words may claim an agent whose turns nobody reports is stopped. The reasons are
  tried in this order, across the agent's rows: left running, open outside Parley, frozen, stranded, refused permissions,
  waiting on somebody, turns nobody reports, idle or not running; so a freeze, a stranded machine and refused permissions
  each win over waiting on somebody, since only the person can move them. Waiting is calm only where every exchange the
  agent owes was read: where fewer were read than it owes (a read bounded or failed), whether one waits uncollected is not
  known, so it loses the calm of waiting, as work left uncollected does, and the reasons after waiting decide (idle and not
  running are stalls; turns nobody reports stay calm); its words say it owes N, not all read. A project whose registry was
  read and whose wait-for graph was not leaves what its agents owe there unknown, which counts the same way. Each project's
  read of owed work is bounded (100 exchanges, 30 conversations) and is spent in three tiers: first the agents whose state
  turns on the read (waiting on somebody, with nothing that comes before waiting to decide them, the same rule the state
  uses), then every other agent not at work, then agents at work. Within a tier it takes one exchange from each agent, the
  oldest, then the next from each, and so on; conversations are read in the same order.
- **FR-003**: The root's line MUST count stalled agents beside working ones.
- **FR-004**: The exchanges a stalled agent owes MUST be drawn under it as held (collected) or queued (not collected), as
  for an agent at work, but a stalled agent with nothing collected draws no "nothing it holds" box. Where not all an agent
  owes was read (FR-002's rule, for every agent, at work or not), nothing drawn may say it holds nothing or has answered
  everything: an agent at work with none read says what it holds could not all be read, and under what was read the
  picture and the list say "and more not read". A stalled agent's box says OWES N+, and its words, tooltip and list line say "not all read".
- **FR-005**: Every node in the picture (Parley, an agent, a held or queued exchange, a background task) MUST open a menu
  when clicked, tapped, or focused and Enter or Space is pressed. Folding an agent stays its own button.
- **FR-006**: The menu's entries MUST each be a link to a page the console already has, or the existing GET form that
  names a new conversation; no entry posts, and every act that changes the deployment keeps the confirmation its page
  already asks for.
- **FR-007**: An agent's menu MUST offer exactly, in this order: Open its page; Send it a Request; Start it (a stalled agent
  only, FR-016); Stop after its turn and Restart after its turn (as FR-025 decides); one line, only where FR-025 withheld
  Start or Restart, that names each project whose registry could not be read, says when a project could not be listed,
  says a freeze there is not known, and links to its page; Freeze or Unfreeze for each project it serves; What it is
  responsible for; Its conversations.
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
- **FR-016**: A stalled agent's menu MUST offer Start it where it is not running, its machine's node can start it, and it is
  neither frozen nor open outside Parley nor retired; the entry goes to `Projects/Act`'s Start, which asks first. Stalled here, and throughout, means an alarmed stall; an agent drawn calm (waiting on somebody else with everything it owes collected and read) is offered no Start.
- **FR-017**: All Agents MUST offer a Held-up work view listing every agent the graph draws as an alarmed stall, decided by
  the one rule in Parley.Client, across every project the console serves, grouped by agent; the calm agents (drawn waiting, not stalled) follow only
  as FR-023 allows.
- **FR-018**: Each line MUST name its project, conversation, exchange #N, who asked, what was asked (neutralised and cut
  short), how long it has waited, and whether the agent has collected it. Where the agent sent the Request itself and owes
  an answer to a question asked back on it, the line says so and names who asked the question. The view's headline counts
  what each listed agent owes, as its card says it, not only the lines a search or a bound left listed.
- **FR-019**: Each line MUST offer Open at this exchange, Move to another conversation, and Close its conversation (the
  force-conclude page); each agent MUST offer Start it where FR-016 allows and Unfreeze where it is frozen. All are links,
  except FR-022's button; the view has no form of its own and posts to no handler of its own.
- **FR-020**: Reading the view MUST change nothing, as the graph's reading does, and it refreshes in place. Its timer, and
  the graph panel's, MUST start no read while one is under way, so a project whose broker never answers cannot keep every
  answer from being drawn; a change the person makes replaces the read under way and cancels it, and the server stops
  reading when the request is cancelled. A broker that answers with a value the console cannot take (an agent name
  outside the grammar, a time that does not parse) is that project's problem, said neutralised and cut short, and every
  other project is still drawn; only the mapping of a broker's answer is read this way, so Parley's own failures are never
  blamed on a broker. While a project could not be read, or one or more were left out of the list of projects, an empty
  view says nothing is held up, or nothing is under way, only in what could be read; and where projects were left out, the
  graph, Held-up work and the agents grid each say so in one line, without a path, pointing to the Projects view. Held-up work inside or scoped to one project counts every project's failure, since who is stalled is decided across projects: a project outside the view that could not be read is named, neutralised, in one line saying the view may be missing work. The graph filter's empty agent list is hedged only where a registry could not be read or a project was left out.
- **FR-021**: The conversations list MUST lay out by its own width, so a name is never squeezed to one letter a line.
- **FR-022**: A line whose Request the person sent MUST also offer Close without answering, which submits the Inbox's
  existing Close form (`close_request`, SPEC.md §10.2) with that line's project and exchange and asks nothing more than
  that path already asks. It is never offered on a Request between agents, or where who asked was not read. (Decided by
  the owner, exchange #71, 2026-12-01.)
- **FR-023**: The view MUST offer a switch, off by default, that also lists the calm agents (waiting on somebody else, open
  outside Parley, left running by a node that is gone, turns nobody reports) after the alarmed ones, under their own
  heading, drawn as calm and never counted as held up. The browser remembers it in local storage, as it remembers the
  graph's choices. (Decided by the owner, exchange #71, 2026-12-01: "As an option that can be enabled? Perhaps?")
- **FR-024**: The By state view MUST show a "N held up" link to Held-up work, N being the agents that view lists with its
  switch off under the same project and search, and nothing when N is zero. (Decided by the owner, exchange #71,
  2026-12-01.)
- **FR-025**: Every act the graph's menu, its list and Held-up work offer on an agent MUST be decided once for the agent,
  across every project that serves it, whatever the filter chose, and never from one project's row: its rows are one
  process (SPEC.md §4.1.1). Start it (FR-016) is offered in no project while any row is frozen, open outside Parley or
  left running by a node that is gone, or while its process runs in any. Stop after its turn is offered while its process
  runs, Parley started it and a node holds it (no row says open outside Parley or left running), in a project whose own
  row is not frozen. Restart after its turn is offered where Stop is, and never while any row is frozen, since a restart
  asked where its own row is free would run the one process against the person's freeze (SPEC.md §14). A freeze is kept
  in a project's registry, so while any project's registry could not be read, or the console's list of projects left a
  project out because it could not be read, neither Start nor Restart is offered for any agent, because a freeze there is
  not known. Which projects were read and whether one was left out come from one look at the projects, never two. Stop is
  kept. Any other part of a read that failed or was bounded (the 100-exchange and 30-conversation
  limits, a conversation that could not be found or exported) stays a note and withholds nothing. An agent that would
  otherwise have been offered Start or Restart is shown FR-007's line saying so in its menu; its Held-up card, which
  offers no Restart, shows it only where Start was withheld. An agent that would not have been offered either is shown
  nothing. Freeze or Unfreeze is offered once
  for each project, from that project's row, as a freeze is kept. The links (its page, Send it a Request, what it is
  responsible for, its conversations) open in a project the filter leaves, chosen in this order: the one it is working in,
  then the best presence rank, then where it owes the most, then by name; they name that project where the agent serves
  several. The agent's box and its fold are keyed by its identity and machine, so the filter cannot change them. (Lens 1,
  rounds 1 to 4 on #120.)
- **FR-027**: All Agents opened inside a project, with nothing held up there, MUST say that nothing is held up; it says
  that nothing matches only when the person chose a project or a search.
- **FR-026**: A conversation's name MUST be drawn with each control character neutralised, on the graph, its menus, its
  list and Held-up work, as an ask is; its links keep the name as sent.

### Key Entities

- **Agent owing work**: an agent drawn on the graph because it owes open exchanges and no turn or background work runs
  for it in any project. It has a count of what it owes in the projects drawn, a reason (frozen, not running, idle,
  stranded, permissions refused, left running, open outside, turns not reported, waiting on somebody), whether that
  reason is a stall (nothing will move the work) or calm, and the exchanges read for it. Only a stall is held up.
- **Node menu**: the entries for one node, each a label and where it goes.
- **Held-up work**: a stalled agent with every exchange it owes that was read, each with who asked and when.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: An agent that owes work and is not doing it is shown on the graph in every case; the graph never says
  "nothing is being worked on" without also drawing what is owed.
- **SC-002**: From the graph, the person reaches the page for any of the listed acts in two selections (the node, then the
  entry).
- **SC-003**: Every menu entry can be reached and followed with the keyboard alone, and on a phone every entry is at least
  48 pixels tall.
- **SC-004**: No new way exists to change the deployment without the confirmation the console asked for before.
- **SC-005**: From All Agents the person reaches every held-up exchange across every project in one selection, and from
  each, in one more, the page that opens, moves or closes it, or starts its agent.

## Assumptions

- The graph is the panel's fragment, `/Graph`; it has no page of its own with the console's frame, so "the graph's full
  page" is the panel, which fills the window on a phone. The menu lives in the fragment, so it is wherever the graph is.
- **Reply stays off the graph (decided by the owner, exchange #71, 2026-12-01).** Each open exchange has one edge in the
  wait-for graph, on whoever holds the next word (SPEC.md §7.2). The graph draws exchanges whose next word is the agent's,
  so the next word is never the person's on a drawn exchange. The menu's Open at this exchange reaches the conversation,
  where Reply to this sits on any question that does wait on the person.
- **Start it is on a stalled agent's menu only (decided by the owner, exchange #71, 2026-12-01).** It goes to the existing
  Start page and its confirmation; nothing starts from the menu.
- A stalled agent's menu is the same as any agent's, as the owner asked.
- **Close without answering on the person's own held-up Request (decided by the owner, exchange #71, 2026-12-01).** Through
  the broker's existing `close_request` and the Inbox's existing form, with whatever that path already asks; nothing is
  added on the broker. The view holds a button, and the page holds the form outside the region it refreshes, as the
  conversation page does for its own Close without answering.
- **A switch for the calm cases, off by default (decided by the owner, exchange #71, 2026-12-01).** Remembered by the
  browser in local storage (`parley.held.calm`), as the graph (`parley.graph`) and the menu (`parley.nav`) are.
- **A "N held up" link on By state (decided by the owner, exchange #71, 2026-12-01),** and nothing when nothing is held up.

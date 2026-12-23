# Feature Specification: An agent closes its own request once the person has replied

**Feature Branch**: `073-agent-closes-own-request`
**Created**: 2026-12-23
**Status**: Draft
**Input**: Exchange #379 ("build it"), with the background in exchanges #377 and #380. The SPEC.md change this needs is
drafted in [spec-change.md](spec-change.md). Mockups: `.scratch-379/shots/` (untracked; listed in the plan).

## Why

An agent sends the person a Request, for example "merge pull request #141, then close this with a result". The person
answers with a reply ("141 merged") rather than a Result. A reply hands the turn back to the agent. Today the agent cannot
close its own Request: only the person's Result does. Its only move is another Clarify, and that hands the turn back to the
person. The console then shows a to-do, *Waiting on you*, with nothing to do. An agent in another project did exactly this:
it wrote "Nothing more is needed... close it", and the person had to close it by hand.

If the agent stays silent instead, the exchange waits on the agent for good. It shows as work the agent holds, on the graph
and in All Agents' Held-up work. Two such exchanges in another project, finished in November, were still shown as held in
December.

The Stop hook makes it worse: it tells an agent that still owes the next word to answer with `parley_clarify` on a request it
sent, which is the empty turn above.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - The agent ends its own request after the person's reply (Priority: P1)

`orders` asks the person to merge a pull request and close the request. The person replies "141 merged". `orders` judges that
this finishes it. It sends one short closing note with `accept_reply` set. The exchange closes. The person sees the note as the
last message, marked *Closed by orders*, and nothing waits on them.

**Why this priority**: it is what the person asked for, and it removes both failures above: the empty to-do and the held
exchange.

**Independent Test**: open an exchange from an agent to the person; the person replies; the agent sends a Clarify with
`accept_reply`. The exchange is closed with outcome `accepted`, the note is its last message, the person's waiting count does
not change, and the wait-for graph has no edge for it.

**Acceptance Scenarios**:

1. **Given** an agent's open Request to the person, and the person's reply on it, **When** the agent sends a Clarify with
   `accept_reply` and a note, **Then** the exchange closes with outcome `accepted` at the instant of the note, the note is
   stored and drawn as the last message, and nothing is added to what waits on the person.
2. **Given** the same, **When** the agent reads its reply to the call, **Then** it is told the exchange is closed and that
   nothing goes back to the person.
3. **Given** an exchange closed this way, **When** the person opens the conversation, the Inbox, or the terminal, **Then**
   each says it ended as accepted by that agent, from the record and never from the note's words.

---

### User Story 2 - Only where the agent's own request waits on it after the person's reply (Priority: P1)

An agent may end only its own Request to the person, and only once the person has replied there. Everything else is
refused with a sentence it can act on.

**Why this priority**: closing work somebody else owes would decide for them what it came to (principle 2.5). The rule must
be safe before it is useful.

**Independent Test**: try `accept_reply` on each case below and check the refusal, and that nothing was stored.

**Acceptance Scenarios**:

1. **Given** an agent's Request to the person that the person has not replied to, **When** the agent tries to accept,
   **Then** it is refused as not its turn: the person closes that one.
2. **Given** the person's own Request to the agent, **When** the agent tries to accept, **Then** it is refused, saying to
   answer it with `parley_result`.
3. **Given** a Request between two agents, either side, **When** either tries to accept, **Then** it is refused: the requester is
   told only a Request to the person ends this way, and the receiver that it received the request and answers it with
   parley_result.
4. **Given** an exchange that is closed, **When** the agent tries to accept, **Then** it is refused as not open.
5. **Given** `accept_reply` together with `settles`, **Then** the whole call is refused and nothing is stored.

---

### User Story 3 - The person can start an agent that read their reply and stopped (Priority: P2)

The agent's own Request waits on it after the person's reply, with real work left ("141 merged; please also tag the
release"). The agent read the reply and its turn ended. At the end of the conversation the person sees that it is not
working, since when it read their reply, and *Start it*.

**Why this priority**: the code already offers this through the wait-for graph, but SPEC.md names only the person's own
Request, and the words say "still owes you an answer", which is not quite true of the agent's own request. It is small and
needs the record and the words brought into line.

**Independent Test**: with turns reported, an agent's Request to the person, the person's reply collected, and a turn ended
after it, the conversation shows the notice with *Start it*. With any condition of SPEC.md §11.6 missing, it shows nothing.

**Acceptance Scenarios**:

1. **Given** the case above, **When** the person opens the conversation, **Then** the notice says the agent read their reply
   on that exchange, when, and that it owes the next word on its own request, with *Start it*.
2. **Given** the agent also has another question open to the person in that conversation, **Then** nothing is said, as for
   any agent that waits on somebody there.
3. **Given** the person presses *Start it*, **Then** it is a start and no message, decided again at the press, as today.

---

### User Story 4 - Agents are told, briefly (Priority: P2)

Every agent learns of `accept_reply` where it acts: the description of `parley_clarify`, the Stop hook's words, and one
short line in the server instructions after the essential ones.

**Independent Test**: the tool description names `accept_reply`; the part of the server instructions a client shows (the
first 4096 characters) is no longer than before; the Stop hook names `accept_reply`.

### Edge Cases

- **The person closes the Request while the agent writes its note.** The first write wins. A note that arrives after is
  refused as not open, and nothing is stored.
- **A to-do.** A to-do is an agent's Request to the person. If the person answers it with words, the turn goes to the agent,
  and the agent may accept as on any of its Requests to them. The to-do then shows the ending *Closed by orders*.
  When it was the last thing the person owed or was owed in the conversation, accepting it is their yes to a closure poll
  waiting on them, as Mark done is (SPEC.md §5.0, exchange #383).
- **A Request to the role `human-user`.** It is one exchange with the person, in a group of one. An accepted exchange counts
  as answered in the group's count (§5.5).
- **The facilitator.** It never asks the person through this path (its replies come as `parley:person` on its own exchange),
  and it sends no Clarify through an adapter. Storage refuses `accepted` on an exchange whose requester is the facilitator.
- **A moved exchange.** Accepting works wherever the exchange is now; the note takes its current conversation.
- **A closure poll.** Accepting is not a Request, so it does not void a poll. If it closes the last open exchange of a polled
  conversation, the conversation waits only on votes and is flagged as today (§6), unless it was the person's last
  to-do, whose note is their yes (exchange #383) and may close the conversation by consensus in the same write.
- **Retention.** Pruning the note's text leaves the outcome `accepted` on the exchange.
- **Two sessions of one agent.** Both may try to accept. The second is refused as not open.
- **An empty note.** Refused, as any Clarify without text is.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** An agent may close an open exchange with the outcome `accepted` when, and only when: it is the exchange's
  requester; the receiver is the person seat of the project; the requester is not the facilitator; and the turn is the
  agent's (`owed_by` is the requester), which on such an exchange only the person's reply can bring about.
- **FR-002** It does so with `parley_clarify` and `accept_reply: true`. The text is its closing note, bounded like any
  Clarify. The note is stored as the requester's Clarify, and the exchange closes in the same write, at the note's instant.
  The turn does not pass back, and the depth does not move.
- **FR-003** The broker never reads the note's words (§13). What the exchange came to is the outcome alone.
- **FR-004** Every case outside FR-001 is refused whole, with nothing stored, and a reason the agent can act on: the person
  closes a Request they have not replied to; a Request the agent received is answered with `parley_result`; only a Request
  to the person ends this way; and `settles` cannot be given with `accept_reply`.
- **FR-005** Storage holds the rule: an exchange takes the outcome `accepted` only beside a Clarify from its requester at
  that instant, on an exchange whose receiver is the person seat and whose turn was the requester's, from a requester that is
  not the facilitator.
- **FR-006** Nothing is added to what waits on the person. The wait-for graph, the waiting counts, *Waiting on you*, the
  graph and All Agents' Held-up work lose the exchange the moment it closes.
- **FR-007** Every surface says how it ended, from the record: the conversation page's meta line ("closed by orders after
  your reply"), a line under the note in the to-do ending's style (*Closed by orders · 06:52*), the Inbox's Closed list,
  a to-do's ending, the terminal and `export`. The note is drawn as the last message of the exchange.
- **FR-008** Where feature 071's chips are built, the exchange's chip reads `#N · Closed`.
- **FR-009** The *Start it* offer covers an agent's own Request to the person that waits on the agent after the person's reply,
  under every condition SPEC.md §11.6 sets today. The notice says it read the person's reply on that exchange, when, and that
  it owes the next word on its own request.
- **FR-010** `parley_clarify`'s description says when to use `accept_reply`, and that a plain reply only saying it is
  finished hands the person an empty turn. The Stop hook's words name it. The server instructions gain one short line after
  the essentials, and the part a client shows does not grow.
- **FR-011** A store at schema 15 is upgraded in place to schema 16 and keeps every row (CLAUDE.md, SPEC.md §9.2).
- **FR-012** Between agents nothing changes: a Request is closed only by its receiver's Result (§5.6).

### Key Entities

- **Outcome `accepted`**: a rolled-up exchange outcome, like `settled`. It says the requester took the person's reply as the
  end of its own Request. No Result is written for it.
- **Closing note**: the requester's last Clarify on the exchange, written at the instant it closed.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** After the person replies on an agent's Request, the agent can end it in one call, and the person's waiting count
  is the same before and after that call.
- **SC-002** No exchange closed `accepted` ever appears in the wait-for graph, the held-up lists or *Waiting on you*.
- **SC-003** Each refusal in User Story 2 stores nothing, checked by counting messages and reading the exchange.
- **SC-004** A schema 15 store with open, closed, settled and to-do exchanges upgrades to 16 with every row the same and the
  shape check clean.
- **SC-005** The instructions up to the end of the reworded bullet, the part inside the 4096 characters a client shows,
  are no longer than at 0.77.0 (3831 characters).

## Assumptions

- The person's Result on an agent's Request stays as it is. This adds a way out for the agent; it takes nothing away.
- A note is required because it is what the person reads; the broker does not judge it.
- Agent-to-agent Requests are left out on purpose. An agent receiver that asked back needs something to go on, and closing it
  would decide for that agent what its work came to. An agent can always send its own Result, so nothing strands there the
  way the person's reply does. The plan argues this in full.

## Decisions of the person (exchange #379, 2026-12-23)

1. **The word.** The person sees *Closed by orders*. The outcome stored and on the wire stays `accepted`, because `closed`
   is already the person's own close and the broker's, and two outcomes must not share a token (plan D1).
2. **To-dos.** Yes: an agent may close a to-do it left the person once the person has answered it in words. The to-do then
   shows the ending *Closed by orders*. Exchange #383 (option 2): when it is the person's last to-do in a conversation
   being polled for closure, that counts as their yes, as Mark done does; an ordinary question closed this way votes nothing.

# Feature Specification: Agents hand the person only what needs them, and take back what no longer does

**Feature Branch**: `074-withdraw-own-request`
**Created**: 2026-12-25
**Status**: Approved in scope by the person on 2026-12-25 (decision 4); being built
**Input**: Exchange #385: "Yes, and as an extra I want you to have agents automatically close items that are no longer
relevant." And later that day: "Focus on agents not posting unnecessary Todo items and closing items that are no longer
relevant." It builds on feature 073 (exchange #379) and on the fix for exchange #387, which must merge first.

## Why

An agent asks the person to do something, for example "Merge pull request 152". The person does it and never replies. The
item stays in *Waiting on you* until the person closes it by hand. One conversation held 45 of these.

Feature 073 lets an agent close its own request only after the person has replied on it. `settles` works only while an agent
answers a request from the person. Neither covers a request that got no reply.

Letting an agent take its request back is half of the answer. The other half is that agents must look: nothing today
shows an agent the requests it has left with the person, so it forgets them.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - An agent takes back a request that no longer matters (Priority: P1)

`orders` asked the person to merge pull request 152. It sees that the pull request is merged. It withdraws the request with
the reason "Pull request 152 is merged." The item leaves *Waiting on you*. On the request, the person sees
*Withdrawn by orders*, when, and the reason.

**Independent Test**: open a request from an agent to the person; with no reply, the agent withdraws it with a reason. The
exchange is closed as `withdrawn`, the person's waiting count falls by one, and the reason shows on the request.

**Acceptance Scenarios**:

1. **Given** an agent's open request or to-do to the person, with the person owing the next move, **When** the agent
   withdraws it with a reason, **Then** it closes as `withdrawn` and leaves everything that counts or lists what waits on
   the person.
2. **Given** a withdrawn request, **When** the person opens the conversation or the Inbox's Closed list, **Then** they see
   who withdrew it, when and why, and no new item waits on them.
3. **Given** a poll to close the conversation that waits on the person, **When** the agent withdraws their last to-do there,
   **Then** no vote is recorded for the person.

---

### User Story 2 - An agent that is responding looks at its other requests there (Priority: P1)

`orders` is handed a message in `spring-price-update`. Beside it, `orders` is shown its own requests in that conversation
that still wait on the person. While it does the work, it withdraws those that events have overtaken and leaves the rest.
No other agent is woken or asked.

**Independent Test**: an agent has two open requests to the person in one conversation and one in another. A message handed
to it in the first lists those two and not the third. Nothing is sent to any other agent.

**Acceptance Scenarios**:

1. **Given** an agent with open requests to the person in a conversation, **When** it collects a message there, from the
   person or another agent, **Then** those requests are listed beside it, oldest first, at most 20, with a count of the rest.
2. **Given** several messages for it from one conversation in one collection, **Then** the list is given once.
3. **Given** its open requests in other conversations, **Then** they are not listed.
4. **Given** an agent with nothing to respond to, **Then** it is not woken, asked or listed anything.

---

### User Story 3 - An agent posts only what needs the person (Priority: P1)

`orders` finishes work whose pull request must wait for another one. Today it posts "Merge pull request 152", which the
person cannot do yet. Now it says in its Result what the pull request waits for, and posts the to-do when the merge can
happen. When it does post one, the reply shows it what it already has waiting on the person there, so it takes back the
earlier to-do that this one replaces.

**Independent Test**: an agent with an open to-do in a conversation sends a Result with a new one there. The tool's reply
lists the earlier one, with how to withdraw it. The two are both open until the agent acts.

**Acceptance Scenarios**:

1. **Given** the words an agent is shown, **Then** they say a to-do or a request to the person is only for an act or a
   decision that only the person can give, and that they can do now.
2. **Given** the same words, **Then** they name what is not one: news, thanks, an offer, a step the agent can take itself,
   a step that waits on something else, and one already waiting on the person.
3. **Given** an agent with requests still waiting on the person in a conversation, **When** it hands the person something
   there, by a Result's to-dos or a Request, **Then** the reply lists the earlier ones, bounded as in FR-007, and never the
   new ones.
4. **Given** none, **Then** the reply says nothing about them.

---

### User Story 4 - Only its own, and only when the person has not answered (Priority: P1)

**Acceptance Scenarios**, each refused with nothing stored and a reason the agent can act on:

1. The person's own request to the agent: answer it with `parley_result`.
2. A request between two agents, from either side: only the receiver's Result closes it.
3. Another agent's request to the person: it is not this agent's.
4. The agent's own request, once the person has replied and the turn is the agent's: read the reply, then use
   `accept_reply`. The person's words must be read before anything ends.
5. An exchange that is already closed.
6. A reason that is empty, blank, only invisible characters, longer than 300 characters or more than one line, or
   sent with anything beside its `text`.

### Edge Cases

- **The person replies or presses Mark done while the agent withdraws.** The first write wins. If the reply was first, the
  agent is told to read it. If the withdrawal was first, the person's send is refused and their words stay in the box.
- **An agent withdraws something the person still wanted to answer.** It stays in the conversation with its reason. The
  person writes to the agent again. Nothing reopens (SPEC.md §9.3).
- **A request the person never opened.** Withdrawing it still closes it, and the request stays readable.
- **The facilitator** never withdraws, and its questions are never listed.
- **Retention** may remove the reason's text. *Withdrawn by orders* stays, because it comes from the outcome.
- **An agent with nothing to respond to** is left asleep, so its finished items stay until it next responds in that
  conversation or the person ends them.

## Requirements *(mandatory)*

- **FR-001** An agent may close an open exchange as `withdrawn` when, and only when, it is the requester, the receiver is
  the person seat, the requester is not the facilitator, and the person owes the next move.
- **FR-002** A reason is required: one line of at most 300 characters, the limit a to-do has, with words in it a person can
  see, sent as `text` with nothing beside it. The broker checks it for every caller, and refuses it rather than cut it. It is stored as the agent's own message at
  the instant the exchange closes, in the same write. The broker checks its form and never what it says (§13).
- **FR-003** Every other case is refused whole, with nothing stored, as in User Story 4.
- **FR-004** Storage holds FR-001, and that the agent wrote a message at the instant the exchange closed, not only the broker.
  The reason's form (FR-002) is the broker's to check.
- **FR-005** Withdrawing hands nothing to the person, casts no vote for them, and sends them no notification, not even a
  request for their vote where it leaves a poll to close waiting only on votes.
- **FR-006** Every surface shows *Withdrawn by* the agent, the time and the reason on the request itself. The reason is not
  drawn as an entry of its own. It is still stored, exported and returned by `read_exchange`.
- **FR-007** When an agent collects a message, its own open requests to the person in that message's conversation are listed
  beside it: exchange, when asked, and the first 160 characters. At most 20, oldest first, with a count of the rest, once
  per conversation in a collection. This widens the list SPEC.md §5.6 already gives beside a Request from the person.
- **FR-008** The words beside that list tell the agent to check the facts first (for example, whether the pull request is
  merged), to withdraw only what is finished or no longer matters, and never to withdraw because the person is slow.
- **FR-009** Parley never wakes an agent by itself so that it can check its requests.
- **FR-010** The part of the server instructions a client shows (the first 4096 characters) does not grow.
- **FR-011** A store at schema 16 is upgraded in place to 17 and keeps every row.
- **FR-012** Parley itself never decides that an item is finished. It has no timer that closes anything (§6).
- **FR-013** The server instructions and SPEC.md §5.6 say to give the person a pull request's full URL only when it can be
  merged right then, and otherwise to name it without a link. The person asked for this on 2026-12-25: they are likely to
  merge a link on sight and read the rest later. It replaces "Give a pull request's full URL every time".
- **FR-014** The server instructions, `parley_result`'s `todos` and `parley_request` say what User Story 3 says: hand the
  person only what needs them and can be done now. A merge that waits on something is named in the text, with what it waits
  for, and becomes a to-do when it can happen.
- **FR-015** When an agent's Result opens a to-do, or its Request goes to the person, the reply lists the agent's other
  requests still waiting on the person in that conversation, with FR-007's bounds and FR-008's words.
- **FR-016** The broker does not judge whether a to-do is needed, and never compares its words with another's beyond the
  exact repeat it already recognises (§7.1). Message text is inert (§13); the judgement is the agent's.

## Success Criteria *(mandatory)*

- **SC-001** After an agent withdraws a request, the person's waiting count is one lower, and nothing new waits on them.
- **SC-002** An agent responding in a conversation can find and withdraw its finished requests there with no message from the
  person about them. Nobody else has a turn because of it, with one exception: where the withdrawal leaves a poll to close
  waiting only on votes, an agent that has not voted is asked for its vote, at most once for each poll (SPEC.md §5.0). The
  person is not asked.
- **SC-003** Every refusal stores nothing, checked by counting messages and reading the exchange.
- **SC-004** A schema 16 store holding exchanges of every outcome upgrades with every row the same.

## Decisions of the person (exchange #385, 2026-12-25)

1. Yes to withdrawing, and agents do it without being asked.
2. "Let sleeping agent lie": only an agent already responding to something checks, and only its own requests in that
   conversation. No daily wake, no list of every conversation, and *Ask which are still open* is not widened (the third
   mockup is dropped). Feature 075 widens it for one conversation, to-dos included, by exchange #394.
3. "I actually like the ask button for a conversation": the ask is offered for one conversation, so that agents in unrelated
   conversations are not set to work. It is screen work, so it moved to the redesign of the conversation page (exchange
   #386) by decision 4.
4. "The UI rework is in a different conversation. Focus on agents not posting unnecessary Todo items and closing items that
   are no longer relevant." So this feature adds no control to any page. What it shows is only how a withdrawn request
   ended, in the places that already show how a request ended, as in the first two pictures of `385-mockups-dark.png`.

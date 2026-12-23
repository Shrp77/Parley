# Feature Specification: When Claude cannot work, say so and get the work going again

**Feature Branch**: `049-runner-cannot-work`
**Created**: 2026-12-09
**Status**: Draft
**Input**: The person, in conversation `stuck-agents`. Exchange #192: "There are 3 agents (including YOU) that are STUCK -
not doing shit. Why and how do we prod the agents to do things again?" Exchange #193: "Turns out the login had expired.
Parley did not show that or a means to handle the login. We need to fix that." Exchange #196: "We also need a button /
central way to kick off any messages that have not been processed because of the agents being 'indisposed'." Their
answers to the mockups (exchanges #193 and #201): "1. Yes, the goal is to get work done, not flag sillybugger crap.
2. Yes 3. Yes". The approved mockups are in the main checkout's git-ignored `artifacts/mockups/049/`.

## Why

On 2026-12-07 Claude's sign-in on the person's machine ran out. Every agent Parley had started there failed each turn
it was given, and kept failing. Nothing in Parley said so. A turn that fails to sign in ends like any other turn, so
every surface showed the agents as attached and idle, with work waiting on them. The person found out hours later, by
noticing that nothing was being done, and had to work out the cause and restart each agent by hand.

The same happens, by the same path, when the account runs out of credit or hits a usage limit. In each case the
runner itself says exactly what is wrong. Parley reads that reply and drops it.

The person's goal is that work gets done. Telling them is not the end of it. Parley should say only what the person
must do themselves (sign in again, add credit), and do everything else itself, including starting the work again once
the cause has gone.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - I'm told at once when Claude can't work, and what to do (Priority: P1)

Claude's sign-in runs out on a machine. Within one failed turn, every page of the web console and the terminal show a
banner. It names the machine and the agents that can't work, says how many messages are waiting for them, says that
nothing is lost, and says the one thing the person must do: on that machine, run `claude /login`. The banner offers
**Sign in again**, which opens the steps, with the command ready to copy.

**Why this priority**: This is the failure the person hit. Being told is the precondition for everything else, and it
alone would have saved the hours.

**Independent Test**: Start a node whose runner answers every turn with Claude's expired-sign-in error, send one of its
agents a Request, and see the banner on every console page and in the terminal, naming the machine, the agent and the
waiting message.

**Acceptance Scenarios**:

1. **Given** an agent started by Parley on machine *devbox*, **When** a turn it is given ends with the runner saying
   the sign-in has expired, **Then** every console page and the terminal show one banner for *devbox* that names the
   agent, counts what waits for it, and says to sign in again on *devbox*; its steps give the command, `claude /login`.
2. **Given** two agents on *devbox* whose turns both failed to sign in, **When** the person looks at any page,
   **Then** they see one banner for *devbox* naming both agents, not one banner each.
3. **Given** the banner, **When** the person opens Sign in again, **Then** they see the steps for that machine, the
   command with a Copy button, which agents wait and what Claude said, quoted as Claude's words and neutralised.
4. **Given** an agent whose turn failed to sign in, **When** the person looks at All Agents, the agent's own page or
   the graph, **Then** the agent reads "can't sign in to Claude", is drawn as held up (as stalled work is today), and
   is listed first.
5. **Given** an agent open outside Parley, **When** its own session fails to sign in, **Then** nothing is shown for
   it, because no node gives it turns and Parley cannot see that failure.

---

### User Story 2 - Work starts again by itself once the cause has gone (Priority: P1)

The person signs in again on the machine. Without pressing anything in Parley, the agents that couldn't work are
started again and collect what waits for them. The banner turns into a short confirmation naming who restarted, then
goes.

**Why this priority**: The person said so: "the goal is to get work done, not flag". Without it, signing in still
leaves every agent stuck until the person restarts each one by hand, which is today's problem.

**Independent Test**: With the banner showing, make the runner start succeeding, and see the agents restarted and
their waiting Requests collected with no action in Parley, then the banner replaced by the confirmation.

**Acceptance Scenarios**:

1. **Given** agents held for an expired sign-in on *devbox*, **When** the sign-in works again, **Then** within
   5 minutes Parley restarts each of them, each collects its waiting messages, and the banner becomes "Signed in on
   *devbox*. billing and orders restarted and are collecting their 3 messages."
2. **Given** an agent held for a usage limit whose runner said when the limit resets, **When** that time passes,
   **Then** Parley tries again then, not before, and on success restarts the held agents on that machine.
3. **Given** the cause has not gone, **When** Parley tries again and the runner fails the same way, **Then** nothing
   changes on screen, and Parley tries again later. It never gives up, and it never tries
   more often than once a minute for a machine.
4. **Given** an agent the person froze, **When** the cause clears, **Then** that agent is not started, because a
   freeze is the person's choice (SPEC.md §14).
5. **Given** the banner, **When** the person presses Restart on one agent themselves, **Then** it is restarted at once
   as today. Pressing it is never required.

---

### User Story 3 - Other reasons Claude can't work get the same treatment (Priority: P2)

The account runs out of credit, or hits a usage limit. The person sees the same banner, with that reason's words and
that reason's one act (add credit, or wait until the limit resets, with the time if the runner gave one). Work starts
again by itself when the reason clears.

**Why this priority**: The person asked for it (question 3, "Yes"). The path is the same as for the sign-in, so it
costs little once that is built, and each of these strands work the same way.

**Independent Test**: For each reason, a runner that answers with that reason's error shows its banner with its own
words and act, and work resumes when the runner succeeds again (or, for a limit with a reset time, after that time).

**Acceptance Scenarios**:

1. **Given** a turn that ends with the runner saying the account is out of credit, **When** the person looks at any
   page, **Then** the banner says Claude is out of credit for the machine's account, names who waits, and says to add
   credit. It does not tell them to sign in.
2. **Given** a turn that ends with a usage limit that resets at 14:00, **When** the person looks, **Then** the banner
   says the limit was reached, that work starts again by itself at 14:00, and that nothing needs doing.
3. **Given** one machine with an expired sign-in and another hitting a usage limit, **When** the person looks,
   **Then** they see two banners, one for each machine and reason.

---

### User Story 4 - One press starts everything that is held up (Priority: P2)

On All Agents' Held-up work, a card at the top, **Start everything that is held up**, lists what one press will do
for each held-up agent: start it now; wait for a reason to clear (with Sign in again or the reason's act); stay frozen
because the person froze it; or nothing, because no node here runs it (open outside Parley, or left running by a node
that has gone). The button names how many agents it will
start. It starts them and nothing else.

**Why this priority**: Exchange #196. After any outage, stopped agents and agents a node lost still owe work, and
today each must be started one at a time.

**Independent Test**: Make a deployment with one stopped agent that owes work, one held for a sign-in, one frozen and
one open outside Parley. Press the button and see only the stopped agent started, and the card say what happened to
each of the others.

**Acceptance Scenarios**:

1. **Given** held-up agents of each kind above, **When** the person presses Start everything, **Then** only the
   agents that can start are started, and the page says what happened to each agent.
2. **Given** the card, **When** the person reads it before pressing, **Then** it says that nothing is sent, closed or
   moved, and names each agent by what will happen to it.
3. **Given** the person's view of the page is out of date, **When** they press, **Then** only agents that are still
   held up and still able to start are started, and an agent already working is left alone.
4. **Given** nothing is held up, **Then** the card is not shown.

---

### Edge Cases

- **A runner's reply that only mentions a sign-in.** An agent's answer that talks about logins is an answer, not a
  failure. Only the runner's own error for a failed turn counts, never the text of a reply (SPEC.md §13: payloads are
  inert).
- **One agent on a machine fails, the others have not had a turn yet.** The banner names the agents seen failing, and
  counts the rest of that machine's waiting work as at risk only once their own turns fail. Sign-in is per machine,
  but Parley does not claim what it has not seen.
- **Several projects.** An agent's checkout serving several projects is one process (SPEC.md §11.6). Each project's
  broker shows the banner for the agents it serves on that machine.
- **The node leaves.** What it reported goes with it, as running turns do. A node that rejoins and still sees the
  failure reports it again.
- **The broker restarts.** It forgets the reason, as it forgets running turns. The next failed turn brings it back.
  Nothing is stored.
- **A machine whose runner is not Claude Code.** A runner whose errors Parley does not recognise shows a failed turn
  as today. Recognising its errors is a later change in the one place that reads the runner's result
  (`ResidentAgent`).
- **The sign-in works for a probe but the next turn fails again.** The banner comes back with the next failure. A
  restart that fails costs nothing but the try.
- **Text from the runner** (its error message) is somebody else's text: it is neutralised and cut to one line before
  it is drawn anywhere.
- **The person is away.** Nothing waits for them except the act only they can do. A usage limit clears itself.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: When a turn ends because the runner could not work, the node MUST report the reason to every project that
  starts the agent: *signed out*, *out of credit*, or *usage limit* (with the reset time when the runner gives one),
  plus the runner's own one-line message.
- **FR-002**: The node MUST decide the reason only from the runner's own error for a failed turn, never from the text
  of a reply, and MUST treat an error it does not recognise as an ordinary failed turn.
- **FR-003**: The broker MUST hold each agent's reason in memory beside its turn state. It MUST clear it when the
  agent's runner next answers, when the reporting node leaves, when the broker restarts, when the stopped process
  has gone after the person stopped or froze the agent, when the person retires or purges it, and when the node starts the agent afresh. A restart keeps it until the new
  process says. Nothing about a reason is stored. A surface shows a reason only for an agent that
  is running and not frozen (SPEC.md §11.1 item 4).
- **FR-004**: An agent with a reason MUST read on every surface as held up with that reason's words ("can't sign in to
  Claude", "Claude is out of credit", "Claude's usage limit reached, resets at 14:00"), instead of any state but working, after a freeze (SPEC.md §11.6),
  and MUST count in the "N held up" link.
- **FR-005**: Every web console page and the terminal MUST show one banner per machine and reason while any agent has
  that reason. It names the machine, the agents, how many messages wait for them, that nothing is lost, and the one
  act only the person can do.
- **FR-006**: For *signed out*, the banner MUST offer Sign in again, which shows the steps for that machine
  (`claude /login`, with a Copy button) and the runner's message. Parley MUST NOT ask for, receive, read or keep the
  person's sign-in or any credential.
- **FR-007**: While agents on a machine are held for a reason, that machine's node MUST try again without the person:
  for *usage limit* with a reset time, at that time, or at the next paced try after it for an agent held because its Claude came and
  went; otherwise at intervals that start at one minute and grow to at
  most 5 minutes. It tries with one held agent, and never more often than once a minute a machine.
- **FR-008**: When a try succeeds, the node MUST restart every agent on that machine held for that reason, except
  frozen ones and one whose own usage limit has not reset, and each MUST collect its waiting work. Where the runner came
  and went (an agent's runner answered, then failed that agent again within ten minutes) in the ten minutes before, the others wait for the first
  answer after those ten minutes (SC-002, SPEC.md §11.1). In the web console the banner MUST become a confirmation naming who
  restarted, only those now working, and go after a short time (two minutes); in the terminal the line goes.
- **FR-009**: Restart MUST stay available on every held agent and MUST work as today. Start it, which gives a running
  agent a turn, MUST NOT be offered to an agent whose own turn failed for a reason Claude cannot work, since the turn would stop the
  same way: the conversation's notice says why, and the held-up card offers the banner's act in its place. The same holds for
  every other act the console offers that gives a running agent a turn: the Inbox's *Ask to look now* is not drawn
  on its row. `parley agents start`, which the person types by name and which also ends a stop, still asks, and says
  that until Claude works a turn stops the same way.
- **FR-010**: All Agents' Held-up work MUST show a Start everything that is held up card when any agent is held up.
  It lists each held-up agent with what one press does to it: starts now, waits for its reason (with that reason's
  act), stays frozen, or is left alone because no node here runs it (open outside Parley, or left running by a node that
  has gone). The button names how many it starts.
- **FR-011**: Start everything MUST start only agents that are, when pressed, held up and able to start. It MUST send,
  close and move nothing. It MUST report what it did for each agent. It MUST be the same act as each agent's own Start
  it, done for each, so that it has one implementation and a door on every surface (`EveryActionHasADoorTests`).
- **FR-012**: The terminal MUST offer the banner, the reason on each agent's row, Sign in again and Start everything,
  on keys declared in its key tables.
- **FR-013**: Any runner text drawn MUST be neutralised and kept to one line on every surface.
- **FR-014**: Nothing about a reason reaches an agent. A reason is the operator's view (SPEC.md §11.6's last
  paragraph), never `agents()`.

### Key Entities

- **Reason an agent can't work**: one of *signed out*, *out of credit*, *usage limit*; the machine; the runner's
  one-line message; when it was first heard; the reset time for a usage limit. Held by the broker in memory
  per agent, cleared as FR-003 says.
- **Machine banner**: derived when read, grouping agents with the same reason on the same machine. Not kept.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: After the first turn that fails for one of the three reasons, the banner is on every console page and
  in the terminal within one refresh of the page, with no action by the person.
- **SC-002**: Once the cause is gone (sign-in renewed or credit added), held agents are working again within
  5 minutes with no action in Parley. For a usage limit with a reset time, within a minute of that time (a minute more for each other agent
  whose limit resets in the same minute, since the machine tries one a minute; at the next try after it where that agent is held because its Claude came and went). Where Claude
  came and went (an agent's runner answered, then failed that agent again within ten minutes) in the ten minutes before, within 15 minutes: until
  then an answer is no proof, and restarting every agent on each one spends the person's usage over and over.
- **SC-003**: Getting from "Claude signed out" to every waiting message collected takes the person one act outside
  Parley (`claude /login`) and none inside it.
- **SC-004**: After any outage, every held-up agent that can start is started with one press.
- **SC-005**: No reply text, however worded, ever raises the banner; only the runner's own error does.

## Assumptions

- Claude Code reports a failed turn's cause in its own result (an error kind, plus a message), separately from any
  reply text, and gives a reset time for a usage limit. The plan confirms the exact forms against the runner and
  isolates them in the one place that reads the runner's result (`ResidentAgent`).
- A restart is needed after a renewed sign-in because a running process may hold the old one. Restarting costs
  little and is what fixed the 2026-12-07 outage.
- The person's machines each have their own Claude sign-in. A banner is per machine because the cause is per machine.
- A retry interval capped at 5 minutes is fast enough for the person and costs nothing, since a turn that fails to
  sign in spends nothing.
- Feature 038's Restart and feature 044's Start it and held-up rule (`WorkNow.Stalled`) are the base; this feature
  adds a reason to them, keeps Restart's act, and withholds Start it's turn while the reason stands (FR-009).
- The icon font subset could not gain the glyphs the mockups drew (`key`, `login`, `restart_alt`, `content_copy`,
  `play_arrow`): the full font is not in the repository. The banner, dialog and button use the glyphs the subset has.

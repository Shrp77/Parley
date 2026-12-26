# Feature Specification: Start, Stop and Restart act on the ticked agents, and a stopped agent stays stopped

**Feature Branch**: `079-stop-the-ticked-agents`
**Created**: 2026-12-26
**Status**: Approved by the person on 2026-12-26 (exchange #415), with both recommendations
**Input**: Exchange #408 (stop or restart the agents, letting them finish first); #411 (the broker always stays active, and stopped agents
stay stopped until the person presses Start); #412: "because we have the selection box on each row, it would read more natural that
restart and stop relate to the selected agents. Similarly starting agents would be limited to the selected ones"

## Why

*Stop* lasts only until the next message, *Freeze* until the next logon, and neither acts on several agents at once. Two words that do
nearly the same thing confuse the person. From now on *Stop* lasts until the person presses *Start*, for one agent or many, and
*Freeze* is gone.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Stop, start and restart the ticked agents (Priority: P1)

1. **Given** ticked agents on All Agents or a project's Agents page, **Then** the bar over the list offers *Start*, *Stop* and *Restart*,
   each with how many of the ticked agents it acts on. One that acts on nobody is disabled and has no number.
2. **When** the person presses *Stop* or *Restart*, **Then** a question names each agent and what happens to it, who is working and for
   how long, background work that ends with it, and under *Left alone* the others with the reason. *Let agents finish first* is on.
3. **When** the person presses *Start*, **Then** every ticked agent that is not running starts at once, with no question, whether or not
   work waits for it. Where memory is low some wait their turn (feature 078).
4. **Given** the header box, **Then** ticking it ticks every agent shown.
5. **Given** *Let agents finish first* is off, **Then** the question says in red who is cut off, and they end after about ten seconds.
6. **When** it is done, **Then** the page says, by name, what was done and what was not.

### User Story 2 - A stopped agent stays stopped (Priority: P1)

1. **Given** a stopped agent, **When** a message, a closure poll, a restart of the broker, an update, a logon, a crash or free memory
   would start it, **Then** it is not started, and the messages are kept.
2. **When** the person starts it, **Then** it starts and is given what waited.
3. **Given** an agent in several projects, **Then** it is stopped in all of them, and work from any of them does not start it, a project served by
   another computer's broker included.
4. **Given** an agent open in an editor, **When** it is stopped, **Then** that session goes on, and nothing starts the agent once it closes.
5. **Given** a sender whose message reaches a stopped agent, **Then** it is told that the agent is stopped and the message is kept.
6. **Given** agents that were frozen before this version, **Then** they are stopped after the update, and nothing starts them by surprise.

### User Story 3 - See what is stopping and stopped (Priority: P1)

1. **Given** agents that are finishing, **Then** a notice says who, and for how long, with *Stop now*, which asks once more, and *Let them carry on*,
   which takes the stop back for those still working and for no other.
2. **Given** stopped agents, **Then** the agents pages say how many, which, and how many messages wait for them, with *Tick them*. More than
   five names read "billing, dispatch, orders and 9 more".
3. Other pages say it only while messages wait for a stopped agent, with *See them*. A conversation says it only of its own agents, with
   *Start orders* beside the message box.

### User Story 4 - The same in the terminal and on the command line (Priority: P2)

1. In the terminal *Space* ticks an agent and *Enter* opens the choices for the ticked agents, or for the row when none is ticked.
2. `parley agents stop`, `start` and `restart` mean the same as the buttons. `freeze` and `unfreeze` are gone, and say what to use instead.

## Requirements *(mandatory)*

- **FR-001** One rule says which agents each act reaches and why the others are left alone, for web, terminal and command line. The broker decides
  again when the act arrives, and the answer is what was done.
- **FR-002** A stop has no time limit while *Let agents finish first* is on. Off, the agent ends after about ten seconds. Neither ends the broker or any
  other agent.
- **FR-003** The stop is kept in the agent's row with when it was made. A rename carries it; a purge ends it.
- **FR-004** The agent's own node refuses to start a stopped agent for any project, as long as one broker that it has reached says it is stopped.
- **FR-005** The safe restart of the broker (`--safe`) goes on working. Its hold is its own: it never shows as the person's stop, never lifts one, and ends at the
  broker's next start.
- **FR-006** A move of a repository keeps its own hold. A move does not lift a stop, and *Start* does not end a move.
- **FR-007** The wait belongs to the broker, so every surface shows it and can take it back.
- **FR-008** Only the person can stop, start or restart. An agent Parley started is refused, as now.
- **FR-009** The bar works without script: *Stop* and *Restart* open a page with the question. *Start* is a POST with the antiforgery token.
- **FR-010** On a phone the bar stays above the bottom navigation, with the other two actions under a menu. Every target is at least 44 px, the tick box included.
- **FR-011** No surface, document or message says *freeze* any more, and SPEC.md states only the new rule.
- **FR-012** No broker stop or restart is offered on a screen (exchange #411).

## Success Criteria *(mandatory)*

- **SC-001** An agent stopped in one project gets no turn from any project for as long as it is stopped, through a broker restart, with mail waiting.
- **SC-002** Stopping ten idle agents at once takes about as long as stopping one.
- **SC-003** A store at schema 18 with frozen, kept-frozen, lapsed and moving agents upgrades in place, and each is what User Story 2.6 and FR-006 say.
- **SC-004** At 1280x800, 800x1280 and 390x844 the bar, the question and the notices match the approved boards.

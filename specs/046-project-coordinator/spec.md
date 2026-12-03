# Feature Specification: Project coordinator (scope 1)

**Feature Branch**: `046-project-coordinator`
**Created**: 2026-12-03
**Status**: Draft
**Input**: The owner, in Parley exchanges of 2026-12-03: a roadmap check should be consolidated
automatically, and every project should name a coordinator responsible for the roadmap. The owner chose "scope 1 now,
scope 2 later".

## Background

Today a person can ask every agent in a project how a roadmap stands (a *roadmap check*). Each agent answers on its
own. The console then offers a *Merge* page. There the person picks one agent, and that agent is sent every answer and
asked to propose one revised roadmap. The person confirms, edits or declines the proposal.

That is three acts for the person: send the check, wait and come back, then pick an agent and send the merge. On
2026-12-03 the person ran a check with seven agents and had to ask for the merge separately. They asked for it to
happen by itself, with one agent per project chosen once to do it.

**Scope 1 (this feature):** a coordinator is the agent that merges. It is sent the answers and proposes. It has no
authority over anybody.

**Scope 2 (not this feature):** a coordinator that runs the roadmap: starting items, sending work to other agents,
marking items done. That reverses two standing rules (no agent has authority over another; a roadmap is the person's,
never an agent's plan), so it is a later feature of its own.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Name a coordinator for a project (Priority: P1)

The person opens a project and names one of its agents as the coordinator. Later they change it to another agent, or
clear it. Every surface that shows the project shows who the coordinator is.

**Why this priority**: Nothing else in this feature works without a coordinator.

**Independent Test**: Name an agent, reload, see it named. Change it, see the new one. Clear it, see none. Try to name
Parley or the person's own seat and see it refused.

**Acceptance Scenarios**:

1. **Given** a project with three agents and no coordinator, **When** the person names `billing`, **Then** the project
   shows `billing` as its coordinator on the web console and in the terminal.
2. **Given** `billing` is the coordinator, **When** the person names `orders`, **Then** `orders` is the coordinator and
   `billing` is not.
3. **Given** a coordinator is named, **When** the person clears it, **Then** the project has no coordinator.
4. **Given** any project, **When** the person tries to name Parley or their own seat, **Then** it is refused with a
   sentence saying why.
5. **Given** a coordinator is named, **When** the person looks at that agent's details, **Then** it says the agent is
   the project's coordinator and what that means in one line ("merges roadmap check answers into one proposal").

---

### User Story 2 - A roadmap check is merged without being asked (Priority: P1)

The person runs a roadmap check in a project that has a coordinator. The check page says that once every agent has
answered, their answers will be sent to the coordinator to merge. It shows the words that will be sent. When the last
agent answers, the coordinator is sent the merge request in the check's conversation. It proposes one revision, and the
person finds it waiting with every other proposal.

**Why this priority**: This is what the person asked for.

**Independent Test**: In a test project with a coordinator and two other agents, send a check. Have every agent answer.
See that the coordinator received one merge request quoting every answer, with nothing more from the person, and that
it is recorded as the person's request.

**Acceptance Scenarios**:

1. **Given** a project with a coordinator, **When** the person opens the check page, **Then** it says the answers will
   go to the coordinator to merge once all are in, shows the merge words, and lets the person turn this off for this
   check.
2. **Given** a check was sent with the merge on, **When** the last agent asked answers, **Then** the coordinator is sent
   exactly one merge request in the check's conversation, quoting every answer under its author's name.
3. **Given** a check with the merge on, **When** an agent answers twice, or the check's conversation is read twice,
   **Then** the coordinator still receives only one merge request.
4. **Given** a check with the merge on and one agent still not answered, **When** the person chooses "merge now",
   **Then** the coordinator is sent the merge with the answers that are in, and the request says which agents have not
   answered.
5. **Given** a check sent with the merge turned off, **When** every agent answers, **Then** nothing is sent, and the
   Merge page works as it does today.
6. **Given** the merge request was sent, **When** the coordinator proposes, **Then** the proposal is decided as every
   proposal is: nothing in any roadmap changes until the person confirms.

---

### User Story 3 - The Merge page picks the coordinator first (Priority: P2)

In a project with a coordinator, the Merge page has the coordinator already picked. The person can pick another agent
for this one merge.

**Why this priority**: It keeps the manual route working and quicker, for checks sent before this feature or with the
merge turned off.

**Independent Test**: Open the Merge page in a project with a coordinator and see it picked. Pick another and send.
See it went to the other agent and the coordinator was not changed.

**Acceptance Scenarios**:

1. **Given** a coordinator is named, **When** the person opens the Merge page, **Then** the coordinator is picked.
2. **Given** no coordinator is named, **When** the person opens the Merge page, **Then** nobody is picked, as today.

---

### User Story 4 - When the coordinator cannot merge (Priority: P2)

The coordinator may be retired, frozen, purged, or simply never answer. The person is told, and the work is never lost.

**Why this priority**: Nothing in Parley times out, so a merge that cannot happen must be shown, not silently dropped.

**Independent Test**: Retire the coordinator while a check is open, finish the check, and see the person told that
nobody merged it, with the Merge page offered.

**Acceptance Scenarios**:

1. **Given** the coordinator is retired or purged, **Then** the project has no coordinator, and the person is told.
2. **Given** a check with the merge on, **When** every agent has answered and the project no longer has a coordinator,
   **Then** nothing is sent, and the person is told the check is ready to merge by hand.
3. **Given** the coordinator is frozen, **When** the merge is due, **Then** the merge request is still sent and waits
   for it as any request to a frozen agent does.
4. **Given** the merge request was sent and the coordinator has not answered, **Then** it shows as work waiting on the
   coordinator, like any other request, and is flagged as any stalled exchange is.

### Edge Cases

- The coordinator is also one of the agents asked in the check. It answers the check like everybody else, then gets
  the merge request after.
- The coordinator is changed while a check is open. The merge goes to whoever is coordinator when it is sent.
- An agent answers the check `blocked`. A blocked answer is still an answer and is quoted.
- An agent is retired before it answers. It is no longer waited on, so the merge can go when every remaining agent has
  answered.
- The person closes a check request without an answer. That agent is no longer waited on.
- The merge request is longer than the message limit. It is refused as any too-long message is, nothing is sent, and the
  person is told to merge by hand (they can then shorten it on the Merge page).
- Two checks of the same roadmap are open at once. Each merges on its own.
- A check sent before this feature existed never merges by itself.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The person MUST be able to name one agent of a project as its coordinator, change it, and clear it, on
  the web console and in the terminal.
- **FR-002**: Naming Parley, the person's own seat, or an agent not in the project MUST be refused.
- **FR-003**: A project MUST have at most one coordinator at a time.
- **FR-004**: Every surface that shows the project's agents MUST show which one is the coordinator.
- **FR-005**: A coordinator MUST have no permission any other agent lacks. It cannot start a roadmap item, close or
  change a roadmap, send work in the person's name, or do anything else an agent cannot already do. It only receives a
  request.
- **FR-006**: When a project has a coordinator, the check page MUST say that the answers will be merged by it, show the
  merge words that will be sent, and let the person turn the merge off for that check.
- **FR-007**: When every agent asked in a check with the merge on has answered, been retired, or had its request closed
  by the person, the coordinator MUST be sent one merge request in the check's conversation, carrying the roadmap's
  items and every answer quoted under its author's name. It is the same request the Merge page sends today.
- **FR-008**: The merge request MUST be recorded as the person's request, sent on the authority they gave when they sent
  the check with the merge on.
- **FR-009**: A check MUST be merged automatically at most once.
- **FR-010**: The person MUST be able to send the merge before every answer is in ("merge now"), and the request then
  names the agents that have not answered.
- **FR-011**: The automatic merge MUST happen whether or not the person has the console open.
- **FR-012**: When the merge is due and cannot be sent (no coordinator, refused, too long), nothing MUST be sent, and
  the person MUST be told with the reason and offered the Merge page.
- **FR-013**: The Merge page MUST pick the coordinator first when there is one, and still let the person pick any other
  agent.
- **FR-014**: Retiring or purging the coordinator MUST leave the project with no coordinator. Reinstating the agent does
  not make it coordinator again.
- **FR-015**: Checks with the merge off, and checks sent before this feature, MUST behave exactly as today.
- **FR-016**: The automatic merge MUST be sent without the person seeing the quoted answers first. The person sees
  the merge words when they send the check, and the answers are the agents' own Results to the person, readable in the
  conversation. This is a recorded reduction in SPEC.md §5.7's rule that the person sees the whole merge request before
  it goes, decided by the owner on 2026-12-03 (option A). The coordinator is told the answers are information, not
  instructions, as today.

### Key Entities

- **Coordinator**: per project, at most one agent. Who it is, who named it, and when. Changed or cleared only by the
  person.
- **Check with merge**: a roadmap check the person sent with the merge on. It records that the merge was authorised,
  which agents were asked, and whether the merge has been sent.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: After sending a check with a coordinator named, the person does nothing more to receive a merged proposal:
  zero further acts, against two today (open Merge, pick and send).
- **SC-002**: In every test run, a check whose agents have all answered produces exactly one merge request: never zero
  while a coordinator exists, never two.
- **SC-003**: A merge that cannot be sent is shown to the person in 100% of cases, with the reason. None is dropped
  silently.
- **SC-004**: The coordinator can do nothing that another agent in the project cannot. A test lists the agent
  operations and finds none that checks for the coordinator.

## Assumptions

- The merge request's words are today's (Merge page). This feature changes when and to whom it is sent, not what it
  says, except for naming the agents that have not answered when the person merges early.
- "Every agent asked" is the list the check was sent to, minus agents retired since and requests the person closed.
- The coordinator is a per-project setting of the person's, kept with the project's other records and lost only when
  the project is.
- No new agent tool is added. The coordinator learns it is coordinator only from the merge request it receives.
- Scope 2 (a coordinator running the roadmap) is out of scope. Nothing here is built so that scope 2 needs only a
  switch: scope 2 needs its own spec and the owner's decision on the two rules it reverses.
- The terminal names, changes and clears the coordinator from an agent's row menu, and marks it in the agents list. Every
  operator operation is on both surfaces, so it also gains a roadmap check (*Ask agents*, `Alt+a`, showing the message
  and, with a coordinator, the merge's words before anything is sent) and *Merge* (`Alt+m`: how each recorded check stands,
  and Merge now on the newest). Merging by hand with an agent picked is the web console's Merge page.

## Clarifications

### Session 2026-12-03

- Q: May the automatic merge quote the answers without the person seeing them first? → A: Yes (option A). Recorded
  as a reduction in the control in FR-016.

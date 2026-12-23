# Feature 059: the console says when nobody is working

**Feature Branch**: `059-says-not-working`
**Created**: 2026-12-14
**Status**: Approved as drawn (project `parley`, exchanges #227 and #233)
**Asked for**: exchanges #225 and #228. A person saw that an agent had read their message and could not tell that it had
stopped. They then saw an agent at work that the graph did not draw, because the graph's filter left out its project.

## User Scenarios & Testing

### User Story 1 - The conversation says the agent stopped, and starts it (Priority: P1)

A person asks `billing` for something. `billing` reads it, its turn ends, and no answer comes. At the end of the conversation
the person reads "billing@server-b is not working. It read this at 10:01 and still owes you an answer." and presses Start it.

**Why this priority**: silence is the failure the person reported. Nothing else on the page says the work has stopped.

**Independent Test**: one request, collected by an agent whose turn has ended. The notice shows, and one press asks for a start.

**Acceptance Scenarios**:

1. **Given** an agent that collected the person's message, owes the answer and has no turn running, **When** the conversation is
   shown, **Then** the notice is the last thing in it, with when it read the message and Start it.
2. **Given** that notice, **When** Start it is pressed, **Then** the agent is asked to start with no page in between, the notice says
   when it was asked, and it cannot be pressed twice.
3. **Given** a start was asked, **When** the agent's turn begins, **Then** the working tile takes the notice's place.
4. **Given** a start was asked, **When** no turn has begun a minute later, **Then** the notice says the start did not work and
   offers Start it again.
5. **Given** the agent's last turn was refused a permission, **Then** the notice says how many were refused and to allow them
   first, and Start it is drawn quieter.
6. **Given** Parley is not running on the agent's machine, **Then** the notice says it cannot be started now and what to check,
   with no button.

### User Story 2 - The graph says what its filter hides (Priority: P2)

A person has filtered the graph to one project. An agent is at work in another. The graph says "1 agent is working outside this
filter", names it, and Show it takes the filter off.

**Why this priority**: the same wrong conclusion, that nothing is happening, in the other place a person looks.

**Independent Test**: two projects, an agent at work in one, the filter set to the other.

**Acceptance Scenarios**:

1. **Given** a filter that leaves out an agent at work, **Then** a notice under the filter counts the agents left out, names one with its
   project, or two, and counts the rest.
2. **Given** that notice, **When** Show it (or Show them) is pressed, **Then** every project and agent chosen in the filter is removed.
3. **Given** a filter, **Then** the line that counts agents with nothing to do says it counts those in this filter.

### User Story 3 - Two small faults from #146 (Priority: P3)

1. **Given** an agent filter that hides the newest message, **When** a message arrives, **Then** a reader who is not at the end of
   what is shown is not moved.
2. **Given** a reply from the Inbox whose outcome is not known, **Then** it is headed as one that may not have been sent, never
   as one that was not.

### Edge Cases

- The agent asked somebody something in this conversation: it is waiting, as it should, so there is no notice. A to-do it left for the
  person, or a question it asked in another conversation, does not count as waiting: the answer here is still owed.
- It read the message, or its turn ended, less than ten seconds ago: nothing is said yet, as another turn may be about to begin.
- Its broker restarted, or its node joined again, while it works on the message: the turn under way is forgotten, so an attached agent is
  said to have stopped only when a turn is known to have ended after it read the message.
- The agent works on something another project asked for: it is working, and the working tile shows.
- It is running background work of its own: no notice.
- It is open outside Parley, or nothing reports its turns: whether it is working is not known, so nothing is claimed.
- The message has not been collected yet: no notice. The page already says so on the message.
- A person froze it, in any project: it cannot be started now, and the notice says so, with the project when it is another one.
- A project could not be read, because its broker is down or slow: an attached agent may be in a turn that project asked for, so the notice
  says that it *may* not be working and why that is not known, with no button. One nothing runs has no turn, but a freeze there is not known: the notice shows, says why it cannot be started, and has no button.
- It is retired in this project and active in another: nothing is said, since no start could bring the answer.
- It owes several answers here: one notice, with the latest time it read one.

## Requirements

- **FR-001** The conversation MUST draw one notice for each agent that owes the person an answer in an open exchange of it, has
  collected the latest message of that exchange sent to it, and is known not to be working, in any project, and not to be waiting on
  anybody in this conversation, a to-do aside. Where a project that may have given an attached agent a turn cannot be read, the notice MUST
  say only that it may not be working, and which project that is.
- **FR-002** The notice MUST say when the agent read the message, from the delivery to that agent and not from who has read the history.
- **FR-003** Start it MUST be offered only where one decision across every project that serves the agent allows it. A freeze anywhere,
  a project that could not be read, or a process no node holds, withholds it. So does Claude being unable to work on the
  agent's machine (feature 049): its node starts it again once Claude works.
- **FR-004** That decision MUST be made again when the button is pressed, and a start that is no longer allowed is not asked.
- **FR-005** Start it MUST act in one press, with no confirmation page, and with no script too.
- **FR-006** A start asked MUST show as Starting until a turn begins or one minute passes. It is not asked again meanwhile,
  from any window, nor from a conversation of another project.
- **FR-007** A start that did not take MUST return the notice to "is not working", say the start did not work, and offer it again.
- **FR-008** A change in the notice MUST be announced once to a screen reader, and the focus MUST stay on the button through a redraw.
- **FR-009** The graph MUST say how many agents its filter leaves out that are at work, name one with its project, or two, and
  offer to take the whole filter off. It shows this also when the filter leaves nothing to draw.
- **FR-010** The graph's count of agents with nothing to do MUST say that it covers only the filter, while there is one.
- **FR-011** Following MUST judge whether the reader is at the newest message by the messages a filter leaves in view.
- **FR-012** The Inbox MUST NOT head an outcome that is not known with words that say it was not sent.
- **FR-013** The notice MUST be told from a message and from the working tile by its words and shape, never by colour alone.

## Success Criteria

- **SC-001** A person who opens a conversation whose agent stopped can say so, and start it, without leaving the page.
- **SC-002** No agent at work in any project is ever said to be not working.
- **SC-003** With a filter on, a person can tell an idle deployment from a filter that hides the work.

## Assumptions

- A minute is enough for a start: a cold start on the machines in use takes under half of that.
- The terminal already says `stopped` beside such an agent and offers Start in its menu, so this feature changes only the web console.
- No wire, schema or protocol change.

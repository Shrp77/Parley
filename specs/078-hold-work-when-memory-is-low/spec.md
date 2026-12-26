# Feature Specification: Parley holds work back when the machine runs low, and comes back after a crash

**Feature Branch**: `078-hold-work-when-memory-is-low`
**Created**: 2026-12-25
**Status**: Draft
**Input**: The person, 2026-12-25: "Yes [make Parley restart itself after a crash] - and I want you to establish a queueing
system that can put tasks on pause when resources on the machine run low. There's no reason why it should crash if it's
aware of the constraints it's working in."
**Builds on**: feature 077 (0.82.0), which must merge first.

## Why

On 2026-12-25 the broker ended twice, at 15:02 and 16:03, because Windows had no memory left to promise. The second time it
stayed down for almost three hours. Three things were missing:

1. Nothing in Parley reads how much memory is left. A node starts every agent that has work, and gives every turn, at once.
2. Agents run test suites and builds side by side, and none of them can see what the others are running.
3. The Windows startup entry does not start the broker again after a crash. The Linux one does.

## What this can and cannot promise

Other programs share the machine, and Parley does not control them. So Parley can promise not to add work when memory is
low, to pause work it started, and to come back if it ends. It cannot promise that the machine never runs out.

**A paused program keeps the memory it has.** Pausing stops it asking for more. Only ending a program gives memory back, and
Parley never ends work to do so: that is the person's choice.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - The broker comes back by itself (Priority: P1)

The broker crashes while the person is away. Within about a minute it runs again, and agents with work go on.

**Independent Test**: end the broker's process with an error; it answers again with nobody doing anything.

**Acceptance Scenarios**:

1. **Given** a broker its startup entry runs, **When** its process ends by a crash, **Then** it is started again within two
   minutes on Windows, Linux and macOS.
2. **Given** a person who ran `parley broker stop`, **When** any time passes, **Then** it stays stopped until they start it
   or log in again.
3. **Given** a broker that came back from a crash, **When** the person opens a surface, **Then** it says when it ended, when
   it came back, and that memory had run out if that is known.
4. **Given** memory still low, **When** the broker comes back, **Then** it serves, and holds agents back (Story 2).

### User Story 2 - Agents wait their turn when memory is low (Priority: P1)

Six agents have work and memory is low. Parley starts none until there is room, then starts them one at a time.

**Independent Test**: with a memory reading set low, ask for three starts; none happens and each is shown as waiting. Set it
high; they start in order, one at a time.

**Acceptance Scenarios**:

1. **Given** low memory, **When** an agent is to be started or given a turn, **Then** it waits in the machine's one queue.
2. **Given** a queue, **When** there is room, **Then** what the person asked for goes first and the rest by age, one at a
   time, with memory read again before each.
3. **Given** a waiting agent, **When** the person looks at it, **Then** they see that it waits for memory, since when, how
   much is free and how much is needed. They may start it anyway.
4. **Given** any wait, however long, **Then** nothing is dropped, refused or closed.
5. **Given** a stop or freeze of a waiting agent, **Then** it leaves the queue.

### User Story 3 - Heavy commands wait too (Priority: P1)

Two agents want to run a full test suite. The first runs. The second is told that memory is low and that Parley will wake it
when there is room. It does other work or ends its turn, and is woken.

**Independent Test**: with memory set low, an agent's test command is held with the reason. Set it high; the agent is given a
turn that says it may run the command.

**Acceptance Scenarios**:

1. **Given** low memory, **When** an agent starts a heavy command or a sub-agent, **Then** it is held before it starts.
   Reading files, editing, git and Parley's own tools are never held.
2. **Given** several heavy commands asked for together, **When** the first is let through, **Then** the room it is expected
   to need counts as taken, so the rest do not all pass on one reading.
3. **Given** a held command, **When** there is room, **Then** its agent is woken, in queue order.
4. **Given** a broker or node that cannot be asked, **Then** the command runs: a check that is down stops nobody's work.

### User Story 4 - Running work is paused before memory runs out (Priority: P2)

Memory falls to the reserve while two suites run. Parley pauses the newest one. The older one finishes, and the paused one
goes on from where it was.

**Independent Test**: with two commands started by agents and memory set to critical, the newest is paused and the other is
not; set it high and the first goes on.

**Acceptance Scenarios**:

1. **Given** critical memory, **When** heavy commands started by this machine's agents run, **Then** the newest is paused,
   and memory is read again before another is.
2. **Given** a paused command, **When** there is room again, **Then** the oldest paused goes on first, before new work.
3. **Given** any moment, **Then** Parley never pauses the broker, an agent itself, or a program the person started.
4. **Given** a node that stops or crashes, **Then** nothing it paused is left paused.
5. **Given** nothing left to pause and memory still critical, **Then** the person is told what uses the most memory.

### Edge Cases

- **A paused test may fail** on its own time limit once it goes on. The agent is told its command was paused, and for how
  long, so it does not read that as a defect.
- **Memory hovers at the limit.** Work is let through at a higher level than it is held at, so it does not flap.
- **Not enough memory even when idle.** The agents would wait for ever, so the person is told, and may lower the limit.
- **A platform whose memory cannot be read**: nothing is held, and the surface says so.

## Requirements *(mandatory)*

- **FR-001**: The machine's memory is read by the node, once for every project it serves. On Windows the reading is what
  Windows can still promise (commit), not only free RAM: on 2026-12-25 there were 17 GB of free RAM and 1.6 GB left to
  promise.
- **FR-002**: Three levels: *enough*, *low* (hold new work) and *critical* (pause running work). Defaults: low under 10% of
  the machine's total or 4 GB, whichever is more; critical under half of that. A person may change them or turn it off.
- **FR-003**: One queue for each machine, across projects.
- **FR-004**: What waits is said on every surface that shows the agent, never as *not working* or *nothing to do*.
- **FR-005**: No agent can put itself ahead, change the limits or skip the queue. Only the person can.
- **FR-006**: Every hold, release, pause and resumption is written in the broker's log with the reading that caused it.
- **FR-007**: Reading memory and deciding must themselves work when memory is low, so they start no process.

## Success Criteria *(mandatory)*

- **SC-001**: With memory held low by a test program, asking for ten agents leaves the broker running and starts none.
- **SC-002**: After a forced crash the broker answers within two minutes, with nobody doing anything.
- **SC-003**: Nothing that waited is lost, including across a crash.

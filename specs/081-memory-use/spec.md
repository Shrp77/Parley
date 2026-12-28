# Feature Specification: Parley learns what commands really take, and shows where the memory went

**Feature Branch**: `081-memory-use`
**Created**: 2026-12-28
**Status**: Draft. The measuring is agreed. For the screens the person chose layout A on 2026-12-28, in a section of its own
**Input**: The person, 2026-12-28: "Your memory allocation / reservation rules may be too strict." Then: "start tracking the actual
usage by command type (remember to differentiate between technologies too - a dotnet test or build might take a bunch more
space than a go equivalent). Another thing we can do is actually add a server memory graph to Parley that shows the 'reserved'
allocation that the user cannot see in Task Manager (or any MacOS / Linux alternative) - that will help visualize the problem
to the user".
**Builds on**: feature 078 (work is held when memory is low) and 0.86.1 (what is left is no longer called free).

## Why

Parley sets 3 GB aside for a minute for every build, test run, container and sub-agent. One number for all of them is wrong
in both directions: a small test waits for room it does not need, and a large build is let through beside another on a guess
that is too low.

And a person cannot see why anything waits. On 2026-12-28 agents waited for 7.7 GB while Task Manager showed about 30 GB
available. Both were right: Windows had promised nearly all it can promise, and most of what was promised was not in use.
Nothing in Parley shows that difference.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Small commands stop waiting for room they do not need (Priority: P1)

An agent runs a small test suite many times a day. After a few runs Parley knows that it takes about 0.4 GB, and lets it
through where it would have been held for 3 GB.

**Why this priority**: it is what the person asked for first, and it helps with no new screen.

**Independent Test**: with a fixed memory reading, run one kind of command several times with a small known use. It is then let
through at a reading at which an unknown kind is held.

**Acceptance Scenarios**:

1. **Given** a kind measured often enough, **When** it is let through, **Then** what is set aside for it is what it was measured
   to take, and not 3 GB.
2. **Given** a kind measured seldom or never, **When** it is let through, **Then** 3 GB is set aside, as today.
3. **Given** `dotnet test` and `go test`, **Then** they are different kinds, and so are `dotnet test` and `dotnet build`.
4. **Given** the same kind in two repositories, **When** one takes 6 GB and the other 0.5, **Then** neither is judged by the other.
5. **Given** a kind that was small and then takes more, **When** it is asked for next, **Then** the larger use counts at once. A use
   that shrinks counts only after several runs.

### User Story 2 - A person sees where the memory went (Priority: P1)

An agent waits for memory while the person's own tools say that half of it is unused. They open the machine's memory in Parley
and see at a glance how much is reserved, how much of that is in use, the line under which Parley holds work, and who holds
the most.

**Why this priority**: the person asked for it, and it answers the question they had to ask an agent twice.

**Independent Test**: with a fixed reading, the page shows the limit, what is reserved, what is in use, what is left, and the
largest programs, and the amounts add up.

**Acceptance Scenarios**:

1. **Given** Windows, **Then** reserved and in use are told apart in words as well as in colour, with one sentence on why the gap matters.
2. **Given** work that waits, **Then** the page says who waits, since when and for how much, and offers *Start anyway*.
3. **Given** any line that says an agent waits for memory, **Then** one press opens this page.
4. **Given** Linux, **Then** it shows the available memory and swap that decide there. **Given** a Mac, **Then** it says that Parley
   cannot read it yet and that nothing waits.
5. **Given** a machine whose node is not connected, **Then** it says so and shows no old reading as if it were now.

### User Story 3 - A person sees it over time (Priority: P2)

They see the last hour, with when work was held.

**Independent Test**: feed readings for an hour; the line, the held periods and the axis match them.

**Acceptance Scenarios**:

1. **Given** a node that has run for an hour, **Then** the hour is drawn, and gaps where nothing was read are gaps.
2. **Given** a node that has just started, **Then** it says since when it has readings.

### User Story 4 - A person sees what Parley has learnt (Priority: P3)

A list of kinds, with the usual amount, how often it was measured, and the first guess while there are too few.

**Independent Test**: after known runs, the list shows them, and *Forget* takes a kind back to the first guess.

### Edge Cases

- **Two heavy commands of one agent at once**, such as in two sub-agents: what one took is not counted for both.
- **A program that stays after the command**, such as a compiler server: the next run finds it there and takes less. The larger use
  must not be forgotten because of that.
- **A command that ends at once** because of a mistake in it measures nothing worth keeping.
- **A command that failed for want of memory**: its use is what it had reached, which is too low.
- **Work outside the agent's own processes**, such as a container's virtual machine: it cannot be measured by looking at the agent's
  processes, and must not be learnt as almost nothing.
- **Names of programs may be private.** What other programs a person runs is shown only to the person.

## Requirements *(mandatory)*

- **FR-001**: The kind of a command is its technology and what it is asked to do, and it is learnt for each repository on each machine.
- **FR-002**: The command's text never leaves the hook: only the kind does. A command line may hold a password.
- **FR-003**: What a command took is the most that it and the programs it started had reserved together, above what was there when it began.
- **FR-004**: What is set aside for a kind is on the high side of its recent runs, never under a small floor, and never over what
  the machine could give.
- **FR-005**: A kind that cannot be measured keeps the first guess, and says so.
- **FR-006**: For a kind that is not known, the amount under which work is held stays as it is. For a known one, what it takes stands
  in place of the 3 GB that is part of that amount: a small one waits for less, a large one for more. The person's own setting
  still decides the amount, and 0 still turns it off.
- **FR-007**: What was learnt is kept across a restart of the node, on the machine it was learnt on.
- **FR-008**: Measuring starts no process, and a measurement that fails stops nothing.
- **FR-009**: The page shows the limit, what is reserved, what is in use, what is left, the line, what waits, and the programs that
  hold the most, grouped by program.
- **FR-010**: Only the person sees the page and the names of programs. No agent operation carries them.
- **FR-011**: Readings over time are kept in memory by the node for a bounded time, and never in the store.
- **FR-012**: The terminal says the same amounts and what waits, in words.

## Success Criteria *(mandatory)*

- **SC-001**: After five runs, a command that takes under 0.5 GB is let through at a reading at which it was held before.
- **SC-002**: The use learnt for a command of known size is within a quarter of it, on Windows and on Linux.
- **SC-003**: A person who sees "waiting for memory" can say what holds the memory after one press.
- **SC-004**: Reading memory costs under 1% of one processor while nothing waits and nobody looks.

## Assumptions

- Recovering a command that failed for want of memory, and asking between the steps of Parley's own test script, were offered in
  exchange #462. The person chose neither, so they are out of this feature.
- The person's answers of 2026-12-28 (exchange #465): layout A, one bar first and the hour below it; the largest programs' names
  and sizes may be sent to the broker for the list; and the page is a section of its own in the main navigation, because under
  All Agents it is hidden. The section's name and place wait for the second round of drawings.

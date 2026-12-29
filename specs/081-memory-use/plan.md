# Plan 081: Parley learns what commands really take, and shows where the memory went

Spec: [spec.md](spec.md). The look: layout A, in a section of its own, *Computers*, approved by the person in exchange #465.

## Decisions

**D1. The hook names the kind, and only the kind leaves it.** `parley_heavy.py` already finds the program and what it is asked to
do. It gives `parley room --kind "dotnet test"`: one of a fixed list built from its own tables (`dotnet test`, `go build`, `npm
test`, `pytest`, `sub-agent`), never a word from the command that is not in those tables. A test program by its own name is `tests`.
A tool older than the flag refuses it and is asked again without, as for `--sub-agent`.

**D2. The node measures, by watching the agent's own processes.** After a command is let through, the first new child of the agent's own
process (not of another command it runs) that starts within ten seconds is the command. Its use is the most that it and all its descendants had reserved together,
read every second until it ends. While two are let through and neither is seen yet, a new process may be the command of either, so
neither takes it. Processes that ran before are noted and never counted, because the system gives an ended process's id to a new one. Reading starts no process: Toolhelp and `PROCESS_MEMORY_COUNTERS_EX.PrivateUsage` on Windows, `/proc` on Linux.

**D3. Not measured, so not learnt:** a container command (its memory is in a virtual machine or a service), a sub-agent (it runs in
the agent's process), a command under two seconds, one
of a session that a person opened, whose process the node does not run, and anything on a Mac. These keep the
first guess, and the list says why.

**D4. What is set aside** is the highest of the last ten runs of that kind in that repository, plus a tenth, between 0.25 GB and a
quarter of the machine. It takes three runs before it is used. One larger run counts at once, because it is the highest. A run that
finds a helper from the last one already there is lower and changes nothing until ten such have passed.

**D4a. What holds a known kind** is the machine's amount less the 3 GB guess that is in it, and never under half of it, plus what the
kind takes. On a machine that can promise 61.6 GB a `go test` of 0.5 GB then goes at 3.7 GB left where it waited for 6.2, and a
build of 9 GB waits for 12.

**D4b. What needs less may pass what needs more**, or D4a would change nothing while a large build is first in the queue. For ten minutes
at a stretch, then ten in which nothing passes, by turns that the whole queue shares, counted from what has waited longest: the first half alone could starve the large one, and the second alone
could stop the machine for one that never gets its room. The place kept for a command that waited is for its kind, or for one that takes no more.

**D5. For how long it is set aside** stays a minute, less what the command is already seen to use: as it grows, the reading shows it,
and the same memory is no longer counted twice. Today it is counted twice for up to a minute, which is part of what felt too strict.

**D6. Kept** in `memory-use.json` beside the node's own configuration, written whole to a new file and moved into place, bounded to
500 kinds. A file that cannot be read is said in the log and started again. It holds the kind, the role of the agent and
the last ten amounts, and no command.

**D7. The page's data goes the way `AskRoom` goes, and is only ever asked for**: the person's page asks the broker, which asks the
node, and hands its answer on without keeping it. The node keeps a reading every 30 seconds for a day, in memory. So a program's name
leaves a computer only while the person looks. (First planned as reports sent all the time, which sent the names unasked.) No agent
operation carries any of it, held by `AgentsRepliesCarryNoTurnTypeTests`.

**D8. Programs are grouped by name, the largest ten**, read on demand while the page is open, by the node, with no command lines and
no window titles.

**D10. The page is put together by the surface** (`Computers` in `Parley.Client`). It asks every project that has an agent on the
computer, takes the newest answer, and names what waits from the answer of the project whose work it is. Its words and sums are
`MemoryWords`', shared with the terminal.

**D9. Version** 0.87.0, protocol 0.41. No schema change: nothing of this is the store's.

## Phases

- **A, the measuring** (Story 1): D1 to D6. Ships alone and changes no screen.
- **B, the page** (Stories 2 and 3): D7 and D8, after the drawing is approved.
- **C, the list of what was learnt** (Story 4), on that page.

## Risks

- The first new child may be another program that the agent started at that moment. The kind then learns a wrong amount, bounded
  by D4, and ten runs wash it out. A guard: only a process that the agent itself
  starts is taken, and neither of two that are let through together.
- `dotnet` build servers outlive the command (D4).
- Watching a tree of 100 processes every second must stay under SC-004: measured before it is built on.
